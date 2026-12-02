using System.Security.Cryptography;

namespace DingLater.Core.Security;

public sealed class FileMasterKeyProvider
{
    private readonly string _keyPath;
    private readonly ISecretProtector _protector;

    public FileMasterKeyProvider(string keyPath, ISecretProtector protector)
    {
        _keyPath = keyPath;
        _protector = protector;
    }

    public byte[] GetOrCreate()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_keyPath)!);
        if (File.Exists(_keyPath))
        {
            return ReadExisting();
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var temporaryPath = $"{_keyPath}.{Guid.NewGuid():N}.new";
        try
        {
            File.WriteAllBytes(temporaryPath, _protector.Protect(key));
            using var publishGate = new Mutex(false, "DingLater.MasterKey.Publish");
            try
            {
                publishGate.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The previous writer exited. The destination is either absent or a complete file.
            }

            try
            {
                File.Move(temporaryPath, _keyPath, overwrite: false);
                return key;
            }
            catch (IOException) when (File.Exists(_keyPath))
            {
                CryptographicOperations.ZeroMemory(key);
                return ReadExisting();
            }
            finally
            {
                publishGate.ReleaseMutex();
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public byte[] ReadExisting()
    {
        try
        {
            return _protector.Unprotect(File.ReadAllBytes(_keyPath));
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new CryptographicException("找不到本地消息库原有的主密钥。请从同一份备份恢复 keys\\master.key 后重试。", exception);
        }
    }
}
