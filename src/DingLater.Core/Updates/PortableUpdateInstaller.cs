namespace DingLater.Core.Updates;

public static class PortableUpdateInstaller
{
    public static void ValidateDirectories(string source, string destination)
    {
        var sourcePrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) + Path.DirectorySeparatorChar;
        var destinationPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        if (sourcePrefix.StartsWith(destinationPrefix, StringComparison.OrdinalIgnoreCase)
            || destinationPrefix.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("下载目录与程序目录不能相同或互相包含，请在设置中选择其他下载目录。");
        }

        PortableUpdatePackage.RejectReparsePoints(source);
        PortableUpdatePackage.RejectReparsePoints(destination);
    }

    // Invoked by the staged helper only after the original process has exited.
    // The backup is retained for recovery, including if the machine loses power.
    public static async Task<string> InstallAsync(string source, string destination, Version version, CancellationToken cancellationToken)
    {
        ValidateDirectories(source, destination);
        var next = await PortableUpdatePackage.ValidateAsync(source, version, cancellationToken).ConfigureAwait(false);
        var previous = await PortableUpdatePackage.ReadManifestAsync(destination, cancellationToken).ConfigureAwait(false);
        if (!UpdatePolicy.TryParseVersion(previous.Version, out var oldVersion) || oldVersion >= version)
        {
            throw new InvalidDataException("仅支持更新到更高版本。");
        }

        var replacements = next.Files.Select(file => file.Path.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previousPaths = previous.Files.Select(file => file.Path.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = previousPaths.Union(replacements, StringComparer.OrdinalIgnoreCase).Append("package-files.json").ToArray();
        replacements.Add("package-files.json");
        previousPaths.Add("package-files.json");
        var backup = PortableUpdatePackage.SafePath(destination, $".dinglater-backup/{previous.Version}-{Guid.NewGuid():N}");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = PortableUpdatePackage.SafePath(destination, relative);
            if (Directory.Exists(target))
            {
                throw new IOException($"更新文件位置已被文件夹占用：{relative}");
            }

            if (File.Exists(target))
            {
                if (!previousPaths.Contains(relative))
                {
                    throw new IOException($"新版文件与程序目录中的个人文件重名，请先移走该文件：{relative}");
                }

                existing.Add(relative);
            }
        }

        foreach (var relative in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var saved = PortableUpdatePackage.SafePath(backup, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.Copy(PortableUpdatePackage.SafePath(destination, relative), saved, overwrite: false);
        }

        var changed = new List<string>();
        try
        {
            foreach (var relative in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = PortableUpdatePackage.SafePath(destination, relative);
                if (replacements.Contains(relative))
                {
                    var parent = Path.GetDirectoryName(target)!;
                    Directory.CreateDirectory(parent);
                    var temporary = Path.Combine(parent, $".dinglater-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        File.Copy(PortableUpdatePackage.SafePath(source, relative), temporary, overwrite: false);
                        File.Move(temporary, target, overwrite: existing.Contains(relative));
                        changed.Add(relative);
                    }
                    finally
                    {
                        File.Delete(temporary);
                    }
                }
                else if (existing.Contains(relative))
                {
                    File.Delete(target);
                    changed.Add(relative);
                }
            }

            await PortableUpdatePackage.ValidateAsync(destination, version, cancellationToken).ConfigureAwait(false);
            return backup;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            foreach (var relative in changed.AsEnumerable().Reverse())
            {
                try
                {
                    var target = PortableUpdatePackage.SafePath(destination, relative);
                    if (existing.Contains(relative))
                    {
                        var saved = PortableUpdatePackage.SafePath(backup, relative);
                        File.Copy(saved, target, overwrite: true);
                    }
                    else if (File.Exists(target))
                    {
                        File.Delete(target);
                    }
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }

            if (errors.Count > 0)
            {
                throw new IOException($"更新失败，部分文件无法恢复。请退出其他实例后从备份恢复：{backup}", new AggregateException(errors.Prepend(failure)));
            }

            throw new IOException($"更新未完成，已恢复原程序。备份：{backup}。{failure.Message}", failure);
        }
    }
}
