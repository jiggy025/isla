using System.Security.Cryptography;
using System.Text.Json;

namespace Isla.Widgets.Clipboard;

/// <summary>
/// Saves pinned clipboard items to %APPDATA%\Isla\pins.dat, encrypted with DPAPI
/// (Windows' Data Protection API). DPAPI ties the key to your Windows login:
/// only you, signed in on this PC, can decrypt the file. No password to manage.
/// </summary>
public sealed class EncryptedPinStore : IPinStore
{
    // Extra "salt" so other apps using DPAPI for the same user can't casually reuse our blob.
    private static readonly byte[] Entropy = "Isla.pins"u8.ToArray();

    private readonly string folder;

    public EncryptedPinStore(string folder) => this.folder = folder;

    private string FilePath => Path.Combine(folder, "pins.dat");

    private sealed record PinDto(string? Text, byte[]? ImagePng); // byte[] becomes base64 in JSON

    // True when pins.dat existed but couldn't be decrypted/read: the next save
    // first moves it to pins.dat.bad, so nothing is silently overwritten.
    private bool loadFailed;

    public IReadOnlyList<ClipContent> Load()
    {
        loadFailed = false;
        try
        {
            if (!File.Exists(FilePath))
            {
                return [];
            }

            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            var dtos = JsonSerializer.Deserialize<List<PinDto>>(plain) ?? [];
            return dtos
                .Where(d => d is not null && (d.Text is not null || d.ImagePng is not null))
                .Select(d => new ClipContent(d.Text, d.Text is null ? d.ImagePng : null))
                .ToList();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            loadFailed = true;
            return []; // Isla keeps working; the old file is set aside on the next save
        }
    }

    public void Save(IReadOnlyList<ClipContent> pins)
    {
        try
        {
            var plain = JsonSerializer.SerializeToUtf8Bytes(pins.Select(p => new PinDto(p.Text, p.ImagePng)).ToList());
            var cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(folder);
            if (loadFailed && File.Exists(FilePath))
            {
                File.Copy(FilePath, FilePath + ".bad", overwrite: true);
                loadFailed = false;
            }
            var temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Pins stay in memory for this session; next pin change tries again.
        }
    }
}
