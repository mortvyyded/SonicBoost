using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SonicBoost.Core.Power;

/// <summary>
/// Прямой доступ к схемам электропитания через powrprof.dll.
///
/// Раньше названия схем вычитывались из stdout утилиты powercfg, а кодировку
/// её вывода приходилось угадывать (OEM/ANSI/UTF-8 зависят от локали, ключа
/// HKCU\Console\CodePage и беты "UTF-8 worldwide"). Любая неверная догадка
/// давала кракозябры вместо названий планов. Win32 API отдаёт UTF-16
/// напрямую, поэтому вопрос кодировки исчезает целиком.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PowerApi
{
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint ErrorNoMoreItems = 259;

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerEnumerate(
        IntPtr RootPowerKey,
        IntPtr SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        uint AccessFlags,
        uint Index,
        byte[]? Buffer,
        ref uint BufferSize);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerReadFriendlyName(
        IntPtr RootPowerKey,
        ref Guid SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        IntPtr PowerSettingGuid,
        byte[]? Buffer,
        ref uint BufferSize);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetActiveScheme(
        IntPtr UserRootPowerKey,
        out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(
        IntPtr UserRootPowerKey,
        ref Guid SchemeGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerDuplicateScheme(
        IntPtr RootPowerKey,
        ref Guid SourceSchemeGuid,
        ref IntPtr DestinationSchemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>GUID всех схем электропитания, зарегистрированных в системе.</summary>
    public static List<Guid> EnumerateSchemes()
    {
        var result = new List<Guid>();

        for (uint index = 0; ; index++)
        {
            uint size = 16;
            var buffer = new byte[size];
            var status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                AccessScheme, index, buffer, ref size);

            if (status == ErrorMoreData)
            {
                buffer = new byte[size];
                status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    AccessScheme, index, buffer, ref size);
            }

            if (status == ErrorNoMoreItems) break;
            if (status != ErrorSuccess) break;
            if (size < 16) break;

            result.Add(new Guid(buffer.AsSpan(0, 16)));
        }

        return result;
    }

    /// <summary>Локализованное имя схемы. Приходит как UTF-16, перекодировка не нужна.</summary>
    public static string ReadFriendlyName(Guid scheme)
    {
        uint size = 0;
        var status = PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);

        if (status != ErrorSuccess && status != ErrorMoreData)
            return scheme.ToString();
        if (size == 0)
            return scheme.ToString();

        var buffer = new byte[size];
        status = PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
        if (status != ErrorSuccess)
            return scheme.ToString();

        var name = Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd((char)0);
        return string.IsNullOrWhiteSpace(name) ? scheme.ToString() : name;
    }

    public static Guid? GetActiveScheme()
    {
        var status = PowerGetActiveScheme(IntPtr.Zero, out var ptr);
        if (status != ErrorSuccess || ptr == IntPtr.Zero) return null;

        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public static void SetActiveScheme(Guid scheme)
    {
        var status = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (status != ErrorSuccess)
            throw new InvalidOperationException($"PowerSetActiveScheme вернул код {status}");
    }

    /// <summary>
    /// Копирует схему и возвращает GUID копии. Именно копии: powrprof
    /// генерирует новый GUID, и полагаться на исходный (как делал старый код
    /// с Ultimate Performance) нельзя — активировать нужно то, что вернулось.
    /// </summary>
    public static Guid DuplicateScheme(Guid source)
    {
        var destination = IntPtr.Zero;
        var status = PowerDuplicateScheme(IntPtr.Zero, ref source, ref destination);

        if (status != ErrorSuccess || destination == IntPtr.Zero)
            throw new InvalidOperationException($"PowerDuplicateScheme вернул код {status}");

        try
        {
            return Marshal.PtrToStructure<Guid>(destination);
        }
        finally
        {
            LocalFree(destination);
        }
    }
}
