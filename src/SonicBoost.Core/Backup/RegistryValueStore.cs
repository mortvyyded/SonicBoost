using Microsoft.Win32;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;

namespace SonicBoost.Core.Backup;

public sealed record RegistryValueSnapshot(bool Exists, RegistryValueKind Kind, object? Value);

public interface IRegistryValueStore
{
    RegistryValueSnapshot Read(string path, string key);
    void Write(string path, string key, RegistryValueKind kind, object value);
    void DeleteValue(string path, string key);
}

public static class RegistryValueCodec
{
    public static string Encode(object? value, RegistryValueKind kind)
    {
        ArgumentNullException.ThrowIfNull(value);
        return kind switch
        {
            RegistryValueKind.DWord => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.String or RegistryValueKind.ExpandString => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
            RegistryValueKind.MultiString => string.Join('\0', (string[])value),
            RegistryValueKind.Binary => Convert.ToHexString((byte[])value),
            _ => throw new NotSupportedException($"Тип значения реестра {kind} не поддерживается для резервной копии.")
        };
    }

    public static object Decode(RegistryValueKind kind, string? value)
    {
        var text = value ?? "";
        return kind switch
        {
            RegistryValueKind.DWord => int.Parse(text, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(text, CultureInfo.InvariantCulture),
            RegistryValueKind.String or RegistryValueKind.ExpandString => text,
            RegistryValueKind.MultiString => text.Split('\0', StringSplitOptions.RemoveEmptyEntries),
            RegistryValueKind.Binary => Convert.FromHexString(text),
            _ => throw new NotSupportedException($"Тип значения реестра {kind} не поддерживается.")
        };
    }

    public static bool Matches(RegistryValueSnapshot snapshot, RegistryValueKind kind, object? expected)
    {
        if (!snapshot.Exists || expected is null)
            return false;

        try
        {
            return Encode(snapshot.Value, snapshot.Kind) == Encode(expected, kind);
        }
        catch
        {
            return false;
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsRegistryValueStore : IRegistryValueStore
{
    public RegistryValueSnapshot Read(string path, string key)
    {
        var (root, subPath) = ParsePath(path);
        using var open = root.OpenSubKey(subPath, false);
        if (open is null || !open.GetValueNames().Any(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase)))
            return new RegistryValueSnapshot(false, RegistryValueKind.Unknown, null);

        var kind = open.GetValueKind(key);
        var value = open.GetValue(key, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new RegistryValueSnapshot(true, kind, value);
    }

    public void Write(string path, string key, RegistryValueKind kind, object value)
    {
        var (root, subPath) = ParsePath(path);
        using var target = root.CreateSubKey(subPath, true)
            ?? throw new UnauthorizedAccessException($"Не удалось открыть ключ: {path}");
        target.SetValue(key, value, kind);
    }

    public void DeleteValue(string path, string key)
    {
        var (root, subPath) = ParsePath(path);
        using var target = root.OpenSubKey(subPath, true);
        target?.DeleteValue(key, false);
    }

    private static (RegistryKey root, string subPath) ParsePath(string path)
    {
        if (path.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase))
            return (Registry.LocalMachine, path[5..]);
        if (path.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase))
            return (Registry.LocalMachine, path[19..]);
        if (path.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
            return (Registry.CurrentUser, path[5..]);
        if (path.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase))
            return (Registry.CurrentUser, path[18..]);
        throw new ArgumentException($"Неподдерживаемый корень реестра: {path}", nameof(path));
    }
}
