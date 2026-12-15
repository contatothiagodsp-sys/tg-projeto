using System.Buffers;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace ThgOptimization.Infrastructure;

public enum VaultPurpose
{
    Settings,
    Intelligence,
    Secrets,
    Guardian,
}

public sealed record VaultReadResult<T>(T? Value, bool WasLegacyPlaintext, bool Tampered, string? Error = null);

/// <summary>
/// Cofre criptográfico local usando AES-256-GCM + HKDF-SHA256 com Master Key protegida por DPAPI (CurrentUser + entropia).
/// Lê arquivos JSON legados em texto claro de forma transparente e sinaliza qualquer adulteração de tag/AAD.
/// </summary>
public sealed class CryptoVault : IDisposable
{
    private static readonly byte[] Magic = "THG1"u8.ToArray();
    private const byte FormatVersion = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly Lazy<CryptoVault> DefaultVault = new(() => new CryptoVault(SecureFolder.User, GetUserSid()));

    private readonly string _directory;
    private readonly string _userSid;
    private readonly byte[] _sidBytes;
    private readonly string _keyMutexName;
    private readonly Lock _keyGate = new();
    private byte[]? _masterKey;
    private bool _disposed;

    public static CryptoVault Default => _testDefault ?? DefaultVault.Value;
    private static CryptoVault? _testDefault;

    /// <summary>Testes de UI: cofre numa pasta temporária, longe da chave real do usuário.</summary>
    internal static void UseDefaultForTests(CryptoVault vault) => _testDefault = vault;
    internal static bool HasTestDefault => _testDefault != null;

    internal static CryptoVault ForDirectory(string directory, string? userSid = null) =>
        new(directory, string.IsNullOrEmpty(userSid) ? GetUserSid() : userSid);

    internal string UserSid => _userSid;

    private CryptoVault(string directory, string userSid)
    {
        _directory = directory;
        _userSid = userSid;
        _sidBytes = Encoding.UTF8.GetBytes(userSid);
        string full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
        _keyMutexName = @"Local\tHgOptimization.VaultKey." + hash;
    }

    private static string GetUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName; }
        catch { return Environment.UserName; }
    }

    private static Mutex? AcquireCrossProcessMutex(string name)
    {
        try
        {
            var m = new Mutex(false, name);
            try
            {
                if (!m.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    m.Dispose();
                    throw new TimeoutException($"Timeout ao aguardar trava de cofre ({name}).");
                }
            }
            catch (AbandonedMutexException) { /* processo anterior caiu mantendo a trava; posse adquirida com segurança */ }
            return m;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteAllBytesThrough(string path, byte[] data)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        fs.Write(data, 0, data.Length);
        fs.Flush(flushToDisk: true);
    }

    private byte[] GetOrCreateMasterKey()
    {
        lock (_keyGate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptoVault));
            if (_masterKey != null) return _masterKey;

            Directory.CreateDirectory(_directory);
            string keyPath = Path.Combine(_directory, "vault.key");
            if (File.Exists(keyPath) && new FileInfo(keyPath).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new CryptographicException("A chave do cofre (vault.key) é um atalho/reparse point e foi recusada.");
            byte[] entropy = Encoding.UTF8.GetBytes("tHgOptimization.CryptoVault.v1|" + _userSid);

            using var crossMutex = AcquireCrossProcessMutex(_keyMutexName);
            try
            {
                if (File.Exists(keyPath))
                {
                    try
                    {
                        byte[] protectedBlob = File.ReadAllBytes(keyPath);
                        byte[] unsealed = ProtectedData.Unprotect(protectedBlob, entropy, DataProtectionScope.CurrentUser);
                        if (unsealed.Length == KeySize)
                        {
                            _masterKey = unsealed;
                            return _masterKey;
                        }
                        AppLog.Warn("crypto-vault", $"Chave local inválida/corrompida em {Path.GetFileName(keyPath)}.");
                        throw new CryptographicException("A chave existente do cofre (vault.key) não corresponde ao tamanho esperado e foi preservada.");
                    }
                    catch (CryptographicException ex)
                    {
                        AppLog.Warn("crypto-vault", $"Chave local não pôde ser aberta em {Path.GetFileName(keyPath)}: {ex.Message}");
                        throw;
                    }
                }

                byte[] mk = new byte[KeySize];
                RandomNumberGenerator.Fill(mk);
                byte[] sealedKey = ProtectedData.Protect(mk, entropy, DataProtectionScope.CurrentUser);
                string tmp = keyPath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
                try
                {
                    WriteAllBytesThrough(tmp, sealedKey);
                    if (File.Exists(keyPath))
                    {
                        // Outro processo criou vault.key enquanto gerávamos a nossa: relê e descarta a nossa.
                        CryptographicOperations.ZeroMemory(mk);
                        byte[] existing = ProtectedData.Unprotect(File.ReadAllBytes(keyPath), entropy, DataProtectionScope.CurrentUser);
                        if (existing.Length != KeySize)
                            throw new CryptographicException("A chave existente do cofre (vault.key) não corresponde ao tamanho esperado e foi preservada.");
                        _masterKey = existing;
                        return _masterKey;
                    }
                    File.Move(tmp, keyPath, overwrite: false);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* limpeza de melhor esforço: o arquivo pode já ter sumido */ }
                }
                _masterKey = mk;
                return _masterKey;
            }
            finally
            {
                try { crossMutex?.ReleaseMutex(); } catch (ApplicationException) { /* o mutex pode já ter sido liberado */ }
            }
        }
    }

    public sealed record VaultHealth(bool MasterKeyPresent, string CipherSuite, int EncryptedFiles, int PlaintextFiles);

    private static readonly string[] DefaultSensitiveFiles =
    {
        "settings.json",
        @"Intelligence\intelligence.json",
        "ddu-job.json",
    };

    private static readonly byte[][] PurposeInfo = Enum.GetValues<VaultPurpose>()
        .Select(p => Encoding.UTF8.GetBytes($"thg.{p.ToString().ToLowerInvariant()}.v1"))
        .ToArray();

    private void DeriveSubkey(VaultPurpose purpose, Span<byte> destination)
    {
        int idx = (int)purpose;
        byte[] info = (uint)idx < (uint)PurposeInfo.Length
            ? PurposeInfo[idx]
            : Encoding.UTF8.GetBytes($"thg.{purpose.ToString().ToLowerInvariant()}.v1");
        lock (_keyGate)
        {
            byte[] mk = GetOrCreateMasterKey();
            HKDF.DeriveKey(HashAlgorithmName.SHA256, mk, destination, _sidBytes, info);
        }
    }

    private const byte FlagHeaderInAad = 1;

    private ReadOnlySpan<byte> FormatAad(VaultPurpose purpose, string contextName, ReadOnlySpan<byte> header, Span<byte> scratch)
    {
        if (contextName.IndexOfAny(['|', '\0']) >= 0)
            throw new ArgumentException("Nome de contexto inválido para AAD do cofre.", nameof(contextName));
        if (Utf8.TryWrite(scratch, CultureInfo.InvariantCulture, $"THGV1|{purpose}|{contextName}|{_userSid}", out int len))
        {
            if (header.IsEmpty) return scratch[..len];
            if (len + 1 + header.Length <= scratch.Length)
            {
                scratch[len] = (byte)'|';
                header.CopyTo(scratch[(len + 1)..]);
                return scratch[..(len + 1 + header.Length)];
            }
        }
        return BuildAad(purpose, contextName, header);
    }

    /// <summary>Audita a saúde do cofre no diretório informado sem descriptografar os dados.</summary>
    public static VaultHealth InspectHealth(string directory, IEnumerable<string>? relativeFiles = null)
    {
        bool keyPresent = File.Exists(Path.Combine(directory, "vault.key"));
        int encrypted = 0, plaintext = 0;
        Span<byte> header = stackalloc byte[Magic.Length + 2 + NonceSize + TagSize];
        foreach (string rel in relativeFiles ?? DefaultSensitiveFiles)
        {
            string full = Path.Combine(directory, rel);
            if (!File.Exists(full)) continue;
            try
            {
                using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
                if (IsVaultBlob(header[..read])) encrypted++;
                else plaintext++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new VaultHealth(keyPresent, "AES-256-GCM + HKDF-SHA256 + DPAPI", encrypted, plaintext);
    }

    private byte[] BuildAad(VaultPurpose purpose, string contextName, ReadOnlySpan<byte> header = default)
    {
        if (contextName.IndexOfAny(['|', '\0']) >= 0)
            throw new ArgumentException("Nome de contexto inválido para AAD do cofre.", nameof(contextName));
        byte[] prefix = Encoding.UTF8.GetBytes($"THGV1|{purpose}|{contextName}|{_userSid}");
        if (header.IsEmpty) return prefix;
        byte[] combined = new byte[prefix.Length + 1 + header.Length];
        prefix.CopyTo(combined, 0);
        combined[prefix.Length] = (byte)'|';
        header.CopyTo(combined.AsSpan(prefix.Length + 1));
        return combined;
    }

    public static bool IsVaultBlob(ReadOnlySpan<byte> data) =>
        data.Length >= Magic.Length + 2 + NonceSize + TagSize &&
        data[..4].SequenceEqual(Magic) &&
        data[4] == FormatVersion;

    public byte[] EncryptBytes(ReadOnlySpan<byte> plaintext, VaultPurpose purpose, string contextName)
    {
        Span<byte> subkey = stackalloc byte[KeySize];
        DeriveSubkey(purpose, subkey);
        try
        {
            int headerLen = Magic.Length + 2; // Magic(4) + Version(1) + Flags(1)
            byte[] output = new byte[headerLen + NonceSize + TagSize + plaintext.Length];
            Magic.AsSpan().CopyTo(output);
            output[4] = FormatVersion;
            output[5] = FlagHeaderInAad;
            Span<byte> aadScratch = stackalloc byte[256];
            ReadOnlySpan<byte> aad = FormatAad(purpose, contextName, output.AsSpan(0, headerLen), aadScratch);

            Span<byte> nonce = output.AsSpan(headerLen, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            Span<byte> tag = output.AsSpan(headerLen + NonceSize, TagSize);
            Span<byte> cipher = output.AsSpan(headerLen + NonceSize + TagSize);

            using var aes = new AesGcm(subkey, TagSize);
            aes.Encrypt(nonce, plaintext, cipher, tag, aad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(subkey);
        }
    }

    public byte[] DecryptBytes(ReadOnlySpan<byte> blob, VaultPurpose purpose, string contextName)
    {
        if (!IsVaultBlob(blob))
            throw new CryptographicException("Formato de cofre inválido.");

        Span<byte> subkey = stackalloc byte[KeySize];
        DeriveSubkey(purpose, subkey);
        try
        {
            int headerLen = Magic.Length + 2;
            byte flags = blob[5];
            if ((flags & ~FlagHeaderInAad) != 0)
                throw new CryptographicException("Cabeçalho do cofre com flags inválidas.");
            Span<byte> aadScratch = stackalloc byte[256];
            ReadOnlySpan<byte> aad = FormatAad(purpose, contextName, (flags & FlagHeaderInAad) != 0 ? blob[..headerLen] : default, aadScratch);
            ReadOnlySpan<byte> nonce = blob.Slice(headerLen, NonceSize);
            ReadOnlySpan<byte> tag = blob.Slice(headerLen + NonceSize, TagSize);
            ReadOnlySpan<byte> cipher = blob[(headerLen + NonceSize + TagSize)..];
            byte[] plain = new byte[cipher.Length];

            using var aes = new AesGcm(subkey, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain, aad);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(subkey);
        }
    }

    public void WriteJsonAtomic<T>(string path, T value, VaultPurpose purpose, JsonSerializerOptions options, bool keepBackup = false, string? contextName = null)
    {
        if (File.Exists(path) && new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException($"O arquivo {Path.GetFileName(path)} é um atalho/reparse point e foi recusado.");
        string dir = Path.GetDirectoryName(path) ?? _directory;
        Directory.CreateDirectory(dir);
        string aadName = string.IsNullOrWhiteSpace(contextName) ? Path.GetFileName(path) : contextName;
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value, options);
        byte[] encrypted = EncryptBytes(jsonBytes, purpose, aadName);
        CryptographicOperations.ZeroMemory(jsonBytes);

        string tmp = path + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            WriteAllBytesThrough(tmp, encrypted);
            if (keepBackup && File.Exists(path))
                File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* limpeza de melhor esforço: o arquivo pode já ter sumido */ }
        }
    }

    public VaultReadResult<T> ReadJsonCompat<T>(string path, VaultPurpose purpose, JsonSerializerOptions options, string? contextName = null, bool allowLegacyPlaintext = true)
    {
        if (!File.Exists(path))
            return new VaultReadResult<T>(default, false, false);

        string aadName = string.IsNullOrWhiteSpace(contextName) ? Path.GetFileName(path) : contextName;
        byte[] raw = File.ReadAllBytes(path);
        if (IsVaultBlob(raw))
        {
            try
            {
                byte[] plain = DecryptBytes(raw, purpose, aadName);
                try
                {
                    var obj = JsonSerializer.Deserialize<T>(plain, options);
                    return new VaultReadResult<T>(obj, false, false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (CryptographicException ex)
            {
                return new VaultReadResult<T>(default, false, Tampered: true, ex.Message);
            }
            catch (JsonException ex)
            {
                return new VaultReadResult<T>(default, false, Tampered: false, ex.Message);
            }
        }

        if (!allowLegacyPlaintext)
        {
            return new VaultReadResult<T>(default, WasLegacyPlaintext: true, Tampered: true,
                "Downgrade para texto claro bloqueado: arquivo já foi migrado para o cofre criptografado.");
        }

        // Arquivo legado em texto claro (JSON): lê para migração transparente no próximo Save().
        try
        {
            var obj = JsonSerializer.Deserialize<T>(raw, options);
            return new VaultReadResult<T>(obj, WasLegacyPlaintext: true, Tampered: false);
        }
        catch (JsonException ex)
        {
            return new VaultReadResult<T>(default, WasLegacyPlaintext: true, Tampered: false, ex.Message);
        }
    }

    private const string SecretPrefix = "thgv1:";

    public string ProtectSecret(string plaintext, string fieldName)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(plaintext.Trim());
        try
        {
            byte[] enc = EncryptBytes(utf8, VaultPurpose.Secrets, fieldName);
            return SecretPrefix + Convert.ToBase64String(enc);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }

    public string? UnprotectSecret(string? storedValue, string fieldName)
    {
        if (string.IsNullOrEmpty(storedValue)) return null;
        if (storedValue.StartsWith(SecretPrefix, StringComparison.Ordinal))
        {
            try
            {
                byte[] blob = Convert.FromBase64String(storedValue[SecretPrefix.Length..]);
                byte[] plain = DecryptBytes(blob, VaultPurpose.Secrets, fieldName);
                try { return Encoding.UTF8.GetString(plain); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            catch
            {
                return null;
            }
        }

        // Fallback legado: ProtectedData direto sem entropia.
        try
        {
            byte[] legacy = ProtectedData.Unprotect(Convert.FromBase64String(storedValue), null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(legacy); }
            finally { CryptographicOperations.ZeroMemory(legacy); }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_keyGate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_masterKey != null)
            {
                CryptographicOperations.ZeroMemory(_masterKey);
                _masterKey = null;
            }
        }
    }
}
