using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Security;

public sealed class EncryptionService : IEncryptionService
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _key;

    public EncryptionService(IOptions<SecurityOptions> options)
    {
        var keyBytes = Convert.FromBase64String(options.Value.FieldEncryptionKey);
        if (keyBytes.Length != 32)
        {
            throw new InvalidOperationException("Security:FieldEncryptionKey must decode to exactly 32 bytes (AES-256).");
        }

        _key = keyBytes;
    }

    public string Encrypt(string plaintext) =>
        Convert.ToBase64String(EncryptBytes(Encoding.UTF8.GetBytes(plaintext)));

    public string Decrypt(string ciphertext) =>
        Encoding.UTF8.GetString(DecryptBytes(Convert.FromBase64String(ciphertext)));

    public byte[] EncryptBytes(byte[] plaintext)
    {
        var nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);

        var ct = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, ct, tag);

        var payload = new byte[NonceSize + ct.Length + TagSize];
        nonce.CopyTo(payload, 0);
        ct.CopyTo(payload, NonceSize);
        tag.CopyTo(payload, NonceSize + ct.Length);
        return payload;
    }

    public byte[] DecryptBytes(byte[] payload)
    {
        if (payload.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Encrypted payload is truncated.");
        }

        var nonce = payload[..NonceSize];
        var tag = payload[^TagSize..];
        var ct = payload[NonceSize..^TagSize];

        var pt = new byte[ct.Length];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, ct, tag, pt);
        return pt;
    }
}
