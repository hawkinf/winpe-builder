using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WinPEBuilder.Core.Adk;

/// <summary>
/// Confere se o instalador baixado é um executável assinado pela Microsoft. Usa o WinVerifyTrust do Windows, que valida de verdade
/// a assinatura (o conteúdo do arquivo bate com o hash assinado e a cadeia chega a uma raiz confiável); só então olha QUEM assinou.
/// (Ler o certificado do arquivo sem validar o conteúdo não protege contra um instalador adulterado.)
/// </summary>
public static class AuthenticodeVerifier
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static bool IsSignedByMicrosoft(string path)
    {
        if (!File.Exists(path) || !IsTrusted(path))
        {
            return false;
        }

        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile é a API que lê o certificado de um arquivo assinado (a assinatura já foi validada acima).
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return IsMicrosoftSubject(certificate.SubjectName);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>true se a organização (O=) do certificado é exatamente "Microsoft Corporation".</summary>
    public static bool IsMicrosoftSubject(X500DistinguishedName subject) =>
        subject.Format(multiLine: true)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Any(l => l.Equals("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase));

    /// <summary>Valida a assinatura Authenticode embutida no arquivo (conteúdo + cadeia). Sem consulta de revogação (funciona offline).</summary>
    public static bool IsTrusted(string path)
    {
        var fileInfo = new WintrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(),
            pcwszFilePath = path,
        };
        var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 0,          // WTD_STATEACTION_IGNORE
                dwProvFlags = 0x00000010,   // WTD_CACHE_ONLY_URL_RETRIEVAL: nada de rede
            };
            var action = GenericVerifyV2;
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WintrustData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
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
}
