using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace ThgOptimization.Infrastructure;

/// <summary>Situação da assinatura Authenticode de um arquivo. As quatro são diferentes e nunca se misturam.</summary>
public enum SignatureState
{
    /// <summary>O arquivo não tem assinatura (build local, por exemplo).</summary>
    Unsigned,
    /// <summary>Assinatura presente e aceita pelo Windows.</summary>
    Valid,
    /// <summary>Assinatura presente e recusada: arquivo alterado, certificado não confiável, revogado ou expirado sem carimbo.</summary>
    Invalid,
    /// <summary>Não deu para verificar (erro do Windows, arquivo inacessível): não se sabe se é confiável.</summary>
    Unverifiable,
}

/// <summary>
/// Resultado da conferência. Subject e KeyId só existem em Valid; Code é o HRESULT do WinVerifyTrust (0 = aceito).
/// KeyId é o SHA-256 (hex) da chave pública do certificado que assinou (SubjectPublicKeyInfo): é ele, e não o texto do
/// Subject, que identifica o assinante.
/// </summary>
public readonly record struct SignatureInfo(SignatureState State, string? Subject, int Code, string? Detail = null, string? KeyId = null);

/// <summary>Quem assinou: o titular (texto, só para mostrar) e a identidade da chave pública (o que é comparado).</summary>
internal readonly record struct SignerIdentity(string Subject, string KeyId);

/// <summary>
/// Conferência de binários externos antes de executar: SHA-256 e assinatura Authenticode (WinVerifyTrust, a mesma
/// verificação que o Windows faz). Tudo que o tHg baixa e executa passa por aqui (ou por DriverManager.VerifyPublisher,
/// que exige o fabricante certo), e a conferência é repetida logo antes de executar, não só ao baixar.
/// </summary>
public static partial class BinaryTrust
{
    private const int TrustENoSignature = unchecked((int)0x800B0100), TrustESubjectFormUnknown = unchecked((int)0x800B0003),
                      TrustEProviderUnknown = unchecked((int)0x800B0001),
                      CertERevocationFailure = unchecked((int)0x800B010E),
                      CryptERevocationOffline = unchecked((int)0x80092013),
                      CryptENoRevocationCheck = unchecked((int)0x80092012);

    /// <summary>Costuras de teste: a chamada ao WinVerifyTrust e a leitura do certificado do arquivo.</summary>
    private static readonly Func<string, int> DefaultTrustProbe = WinVerifyTrustFile;
    private static readonly Func<string, SignerIdentity> DefaultSignerProbe = ReadSigner;
    internal static Func<string, int> TrustProbe = DefaultTrustProbe;
    internal static Func<string, SignerIdentity> SignerProbe = DefaultSignerProbe;

    internal static IReadOnlySet<string> SuccessorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static string Sha256(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    public static bool IsSha256Hex(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);

    /// <summary>
    /// Executa WinVerifyTrust no arquivo informado (ou handle aberto, evitando TOCTOU).
    /// Sem WTD_LIFETIME_SIGNING_FLAG: carimbos de tempo válidos não expiram depois que o certificado caduca.
    /// Sem acesso à CRL/OCSP online (0x800B010E ou 0x80092013), tenta apenas com cache local; nunca ignora revogação (0x800B010C).
    /// </summary>
    internal static int WinVerifyTrustFile(string path) => WinVerifyTrustFile(path, cacheOnlyRevocation: false);

    internal static int WinVerifyTrustFile(string path, bool cacheOnlyRevocation, SafeFileHandle? heldHandle = null) =>
        VerifyWinTrustCore(path, cacheOnlyRevocation, heldHandle, extractSigner: false, out _);

    private static int VerifyWinTrustCore(string path, bool cacheOnlyRevocation, SafeFileHandle? heldHandle, bool extractSigner, out SignerIdentity? signer)
    {
        signer = null;
        const uint WtdUiNone = 2;
        const uint WtdRevokeWholeChain = 1;
        const uint WtdChoiceFile = 1;
        const uint WtdStateVerify = 1;
        const uint WtdStateClose = 2;
        const uint WtdRevocationCheckChain = 0x40;
        const uint WtdCacheOnlyUrlRetrieval = 0x1000;

        int Invoke(uint flags, out SignerIdentity? extracted)
        {
            extracted = null;
            bool closeHandle = false;
            SafeFileHandle? handleToUse = heldHandle;
            if (handleToUse != null && !handleToUse.IsInvalid)
            {
                handleToUse.DangerousAddRef(ref closeHandle);
            }
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                var file = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = path,
                    hFile = closeHandle ? handleToUse!.DangerousGetHandle() : IntPtr.Zero,
                    pgKnownSubject = IntPtr.Zero,
                };
                Marshal.StructureToPtr(file, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = WtdUiNone,
                    fdwRevocationChecks = WtdRevokeWholeChain,
                    dwUnionChoice = WtdChoiceFile,
                    pFile = pFile,
                    dwStateAction = WtdStateVerify,
                    dwProvFlags = flags,
                };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                try
                {
                    int hr = WinVerifyTrust(new IntPtr(-1), action, ref data);
                    if (hr == 0 && extractSigner && data.hWVTStateData != IntPtr.Zero)
                        extracted = ExtractSignerFromStateData(data.hWVTStateData);
                    return hr;
                }
                finally
                {
                    data.dwStateAction = WtdStateClose;
                    WinVerifyTrust(new IntPtr(-1), action, ref data);
                }
            }
            finally
            {
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                Marshal.FreeHGlobal(pFile);
                if (closeHandle && handleToUse != null) handleToUse.DangerousRelease();
            }
        }

        uint baseFlags = WtdRevocationCheckChain | (cacheOnlyRevocation ? WtdCacheOnlyUrlRetrieval : 0u);
        int hr = Invoke(baseFlags, out signer);
        if (!cacheOnlyRevocation && (hr == CertERevocationFailure || hr == CryptERevocationOffline))
            hr = Invoke(baseFlags | WtdCacheOnlyUrlRetrieval, out signer);
        return hr;
    }

    private static SignerIdentity? ExtractSignerFromStateData(IntPtr stateData)
    {
        IntPtr provData = WTHelperProvDataFromStateData(stateData);
        if (provData == IntPtr.Zero) return null;
        IntPtr pSigner = WTHelperGetProvSignerFromChain(provData, 0, false, 0);
        if (pSigner == IntPtr.Zero) return null;
        IntPtr pProvCert = WTHelperGetProvCertFromChain(pSigner, 0);
        if (pProvCert == IntPtr.Zero) return null;
        var provCert = Marshal.PtrToStructure<CRYPT_PROVIDER_CERT>(pProvCert);
        if (provCert.pCert == IntPtr.Zero) return null;
        var certCtx = Marshal.PtrToStructure<CERT_CONTEXT>(provCert.pCert);
        if (certCtx.pbCertEncoded == IntPtr.Zero || certCtx.cbCertEncoded <= 0 || certCtx.cbCertEncoded > 1024 * 1024) return null;
        byte[] raw = new byte[certCtx.cbCertEncoded];
        Marshal.Copy(certCtx.pbCertEncoded, raw, 0, raw.Length);
        using var cert = X509CertificateLoader.LoadCertificate(raw);
        return new SignerIdentity(cert.Subject, KeyIdOf(cert));
    }

    private static SignerIdentity ReadSigner(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int hr = VerifyWinTrustCore(path, cacheOnlyRevocation: false, fs.SafeFileHandle, extractSigner: true, out var extracted);
        if (extracted is { } s) return s;
        if (hr != 0) throw new InvalidDataException($"Falha ao ler certificado (0x{hr:X8}).");
        throw new InvalidDataException("Assinatura sem certificado extraível.");
    }

    /// <summary>Identidade da chave: SHA-256 do SubjectPublicKeyInfo (algoritmo, parâmetros e chave), em hex.</summary>
    internal static string KeyIdOf(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));

    /// <summary>
    /// Assinatura recusada pelo Windows (0x800Bxxxx de certificado/confiança e 0x8009xxxx de conteúdo adulterado).
    /// Qualquer outro código de erro é falha técnica: fica como "não verificável", nunca como "sem assinatura".
    /// </summary>
    internal static SignatureState Classify(int trust) => trust switch
    {
        0 => SignatureState.Valid,
        TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown => SignatureState.Unsigned,
        CertERevocationFailure or CryptERevocationOffline or CryptENoRevocationCheck => SignatureState.Unverifiable,
        _ when (trust & unchecked((int)0xFFFF0000)) is unchecked((int)0x800B0000) or unchecked((int)0x80090000) => SignatureState.Invalid,
        _ => SignatureState.Unverifiable,
    };

    /// <summary>Confere a assinatura sem lançar exceção: o resultado diz em qual das quatro situações o arquivo está.</summary>
    public static SignatureInfo Inspect(string path)
    {
        bool defaultProbes = ReferenceEquals(TrustProbe, DefaultTrustProbe)
                             && ReferenceEquals(SignerProbe, DefaultSignerProbe);
        if (defaultProbes)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                int hr = VerifyWinTrustCore(path, cacheOnlyRevocation: false, fs.SafeFileHandle, extractSigner: true, out var extracted);
                var st = Classify(hr);
                if (st != SignatureState.Valid) return new(st, null, hr);
                if (extracted is not { } s) return new(SignatureState.Unverifiable, null, 0, "certificado não extraído do estado Authenticode");
                if (string.IsNullOrEmpty(s.Subject)) return new(SignatureState.Unverifiable, null, 0, "certificado sem titular");
                if (!IsSha256Hex(s.KeyId)) return new(SignatureState.Unverifiable, null, 0, "certificado sem chave pública legível");
                return new(SignatureState.Valid, s.Subject, 0, null, s.KeyId);
            }
            catch (Exception ex) { return new(SignatureState.Unverifiable, null, 0, $"{ex.GetType().Name}: {ex.Message}"); }
        }

        int trust;
        try { trust = TrustProbe(path); }
        catch (Exception ex) { return new(SignatureState.Unverifiable, null, 0, $"{ex.GetType().Name}: {ex.Message}"); }
        var state = Classify(trust);
        if (state != SignatureState.Valid) return new(state, null, trust);
        try
        {
            var signer = SignerProbe(path);
            if (string.IsNullOrEmpty(signer.Subject)) return new(SignatureState.Unverifiable, null, 0, "certificado sem titular");
            if (!IsSha256Hex(signer.KeyId)) return new(SignatureState.Unverifiable, null, 0, "certificado sem chave pública legível");
            return new(SignatureState.Valid, signer.Subject, 0, null, signer.KeyId);
        }
        catch (Exception ex) { return new(SignatureState.Unverifiable, null, 0, $"{ex.GetType().Name}: {ex.Message}"); }
    }

    public static string? Signer(string path)
    {
        var info = Inspect(path);
        return info.State switch
        {
            SignatureState.Unsigned => null,
            SignatureState.Valid => info.Subject,
            SignatureState.Invalid => throw new InvalidDataException($"Assinatura digital inválida (0x{info.Code:X8})."),
            _ => throw new InvalidDataException($"Não foi possível verificar a assinatura digital ({Describe(info)})."),
        };
    }

    private static string Describe(SignatureInfo info) => info.Detail ?? $"0x{info.Code:X8}";

    public static void VerifyUpdate(string path, string expectedSha256) => VerifyUpdate(path, expectedSha256, Environment.ProcessPath);

    internal static void VerifyUpdate(string path, string expectedSha256, string? selfPath)
    {
        if (!IsSha256Hex(expectedSha256))
            throw new InvalidDataException("O SHA-256 publicado para a versão nova é inválido: atualização recusada.");
        if (!Sha256(path).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O arquivo baixado não confere com o publicado (SHA-256 diferente).");
        var mine = selfPath is { Length: > 0 }
            ? Inspect(selfPath)
            : new SignatureInfo(SignatureState.Unverifiable, null, 0, "caminho do tHg em execução desconhecido");
        CheckSameSigner(mine, Inspect(path));
    }

    internal static void CheckSameSigner(SignatureInfo mine, SignatureInfo theirs) => CheckSameSigner(mine, theirs, SuccessorKeys);

    internal static void CheckSameSigner(SignatureInfo mine, SignatureInfo theirs, IReadOnlySet<string> successorKeys)
    {
        switch (theirs.State)
        {
            case SignatureState.Invalid:
                throw new InvalidDataException($"Assinatura digital inválida (0x{theirs.Code:X8}).");
            case SignatureState.Unverifiable:
                throw new InvalidDataException($"Não foi possível verificar a assinatura digital do instalador ({Describe(theirs)}): atualização recusada.");
        }
        switch (mine.State)
        {
            case SignatureState.Unsigned:
                return;
            case SignatureState.Invalid:
                throw new InvalidDataException($"A assinatura digital deste tHg está inválida (0x{mine.Code:X8}): atualização recusada. " +
                                               "Baixe o instalador na página oficial.");
            case SignatureState.Unverifiable:
                throw new InvalidDataException($"Não foi possível verificar a assinatura digital deste tHg ({Describe(mine)}): atualização recusada. " +
                                                         "Tente de novo ou baixe o instalador na página oficial.");
        }
        if (theirs.State == SignatureState.Unsigned)
            throw new InvalidDataException("O instalador novo não tem assinatura digital, e esta versão do tHg tem: atualização recusada.");
        if (!IsSha256Hex(mine.KeyId) || !IsSha256Hex(theirs.KeyId))
            throw new InvalidDataException("Não foi possível identificar a chave que assinou o tHg ou o instalador: atualização recusada.");
        if (string.Equals(mine.KeyId, theirs.KeyId, StringComparison.OrdinalIgnoreCase)) return;
        if (successorKeys.Contains(theirs.KeyId!)) return;
        throw new InvalidDataException(string.Equals(mine.Subject, theirs.Subject, StringComparison.Ordinal)
            ? "O instalador novo traz o mesmo nome de assinante, mas foi assinado com outra chave: atualização recusada. " +
              "Se o certificado do tHg mudou, baixe o instalador na página oficial."
            : $"O instalador novo está assinado por outro emissor ({theirs.Subject}): atualização recusada.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CRYPT_PROVIDER_CERT
    {
        public uint cbStruct;
        public IntPtr pCert;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CERT_CONTEXT
    {
        public uint dwCertEncodingType;
        public IntPtr pbCertEncoded;
        public int cbCertEncoded;
        public IntPtr pCertInfo;
        public IntPtr hCertStore;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);

    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);
}

/// <summary>Falha transitória ao consultar revogação/estado Authenticode: não significa arquivo adulterado e não deve apagá-lo.</summary>
internal sealed class UnverifiableSignatureException(string message) : IOException(message);
