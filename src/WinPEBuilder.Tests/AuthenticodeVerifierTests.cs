using System.Security.Cryptography.X509Certificates;
using WinPEBuilder.Core.Adk;

namespace WinPEBuilder.Tests;

/// <summary>Validação real da assinatura do instalador (WinVerifyTrust), incluindo arquivo adulterado.</summary>
public sealed class AuthenticodeVerifierTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wpb-sig-" + Guid.NewGuid().ToString("N"));

    /// <summary>Um executável da Microsoft com assinatura EMBUTIDA (o dotnet.exe do SDK que compila este projeto).</summary>
    private static string? SignedMicrosoftFile()
    {
        var path = Path.Combine(Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p) == "dotnet"
            ? Path.GetDirectoryName(p)!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"), "dotnet.exe");
        return File.Exists(path) && AuthenticodeVerifier.IsTrusted(path) ? path : null;
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void RealMicrosoftSignedFile_IsAccepted()
    {
        var file = SignedMicrosoftFile();
        if (file is null)
        {
            return; // sem um exe da Microsoft com assinatura embutida neste PC: nada a provar
        }

        Assert.True(AuthenticodeVerifier.IsSignedByMicrosoft(file));
    }

    [Fact]
    public void TamperedSignedFile_IsRejected_EvenThoughItStillCarriesTheMicrosoftCertificate()
    {
        var file = SignedMicrosoftFile();
        if (file is null)
        {
            return;
        }

        Directory.CreateDirectory(_temp);
        var copy = Path.Combine(_temp, "dotnet.exe");
        File.Copy(file, copy);
        Assert.True(AuthenticodeVerifier.IsSignedByMicrosoft(copy)); // a cópia intacta continua válida

        var bytes = File.ReadAllBytes(copy);
        bytes[bytes.Length / 4] ^= 0xFF; // dentro de uma seção: muda o hash assinado
        File.WriteAllBytes(copy, bytes);

        Assert.False(AuthenticodeVerifier.IsTrusted(copy));
        Assert.False(AuthenticodeVerifier.IsSignedByMicrosoft(copy));
    }

    [Fact]
    public void MissingFile_IsRejected() =>
        Assert.False(AuthenticodeVerifier.IsSignedByMicrosoft(Path.Combine(_temp, "nao-existe.exe")));

    [Theory]
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, C=US", true)]
    [InlineData("CN=Instalador, O=Not Microsoft Corporation, C=US", false)]
    [InlineData("CN=x, O=Microsoft Corporation Fake, C=US", false)]
    [InlineData("CN=O=Microsoft Corporation, O=Outra Empresa", false)]
    public void OnlyTheOrganizationFieldCounts_NotAnySubstring(string subject, bool expected) =>
        Assert.Equal(expected, AuthenticodeVerifier.IsMicrosoftSubject(new X500DistinguishedName(subject)));
}
