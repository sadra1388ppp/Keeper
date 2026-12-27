using Keeper.Desktop.Services;

namespace Keeper.Desktop.Models;

public sealed class ProtectedFileRecord
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string OriginalFilePath { get; set; } = string.Empty;
    public string OpenFilePath { get; set; } = string.Empty;
    public string OriginalExtension { get; set; } = string.Empty;
    public bool KeepOriginalExtension { get; set; } = true;
    public string SaltBase64 { get; set; } = string.Empty;
    public string PasswordHashBase64 { get; set; } = string.Empty;
    public int Iterations { get; set; } = 600_000;
    public string DefaultApplicationPath { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = TehranTime.UtcNow;
}
