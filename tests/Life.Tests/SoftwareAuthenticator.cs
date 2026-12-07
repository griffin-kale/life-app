using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Life.Tests;

/// <summary>
/// A passkey in software, only for tests: an ES256 key that answers WebAuthn requests the way a phone would.
/// Lives in the test project and never ships.
/// </summary>
public sealed class SoftwareAuthenticator : IDisposable
{
    private static readonly string[] Transports = ["internal"];
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private uint signCount;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    public string? UserHandle { get; private set; }

    public bool VerifiesUser { get; set; } = true;

    public string Origin { get; set; } = "https://localhost";

    public string RpId { get; set; } = "localhost";

    /// <summary>The public key as COSE, for tests that store the passkey directly.</summary>
    public byte[] CoseKey
    {
        get
        {
            var parameters = key.ExportParameters(false);
            return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. parameters.Q.X!, 0x22, 0x58, 0x20, .. parameters.Q.Y!];
        }
    }

    /// <summary>Makes this passkey answer for a person that was created without a ceremony.</summary>
    public void BelongTo(Guid userId) => UserHandle = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(userId.ToString()));

    /// <summary>Answers navigator.credentials.create().</summary>
    public string Create(string optionsJson)
    {
        using var options = JsonDocument.Parse(optionsJson);
        var challenge = options.RootElement.GetProperty("challenge").GetString()!;
        UserHandle = options.RootElement.GetProperty("user").GetProperty("id").GetString();
        var clientData = ClientData("webauthn.create", challenge);

        var parameters = key.ExportParameters(false);
        byte[] coseKey = [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. parameters.Q.X!, 0x22, 0x58, 0x20, .. parameters.Q.Y!];
        byte[] authData = [.. AuthenticatorData(attested: true), .. new byte[16], (byte)(CredentialId.Length >> 8), (byte)CredentialId.Length, .. CredentialId, .. coseKey];
        byte[] attestationObject =
        [
            0xA3,
            0x63, .. "fmt"u8, 0x64, .. "none"u8,
            0x67, .. "attStmt"u8, 0xA0,
            0x68, .. "authData"u8, 0x59, (byte)(authData.Length >> 8), (byte)authData.Length, .. authData,
        ];

        return JsonSerializer.Serialize(new
        {
            id = WebEncoders.Base64UrlEncode(CredentialId),
            rawId = WebEncoders.Base64UrlEncode(CredentialId),
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                attestationObject = WebEncoders.Base64UrlEncode(attestationObject),
                transports = Transports,
            },
        });
    }

    /// <summary>Answers navigator.credentials.get().</summary>
    public string Get(string optionsJson, bool breakSignature = false)
    {
        using var options = JsonDocument.Parse(optionsJson);
        var clientData = ClientData("webauthn.get", options.RootElement.GetProperty("challenge").GetString()!);
        signCount++;
        var authData = AuthenticatorData(attested: false);
        var signature = key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (breakSignature)
        {
            signature[^1] ^= 0x01;
        }

        return JsonSerializer.Serialize(new
        {
            id = WebEncoders.Base64UrlEncode(CredentialId),
            rawId = WebEncoders.Base64UrlEncode(CredentialId),
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                authenticatorData = WebEncoders.Base64UrlEncode(authData),
                signature = WebEncoders.Base64UrlEncode(signature),
                userHandle = UserHandle,
            },
        });
    }

    public void Dispose() => key.Dispose();

    private byte[] ClientData(string type, string challenge)
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, challenge, origin = Origin, crossOrigin = false }));

    private byte[] AuthenticatorData(bool attested)
    {
        // Flags: user present 0x01, user verified 0x04, attested credential data 0x40.
        var flags = (byte)(0x01 | (VerifiesUser ? 0x04 : 0x00) | (attested ? 0x40 : 0x00));
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(RpId)), flags, (byte)(signCount >> 24), (byte)(signCount >> 16), (byte)(signCount >> 8), (byte)signCount];
    }
}
