using SonicBoost.Core.Infrastructure;
using SonicBoost.Core.Tweaks.Models;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SonicBoost.Core.Gaming;

public static class GameProfileTransfer
{
    public const int CurrentFormatVersion = 1;
    public const int MaxFileBytes = 256 * 1024;

    private static readonly Regex IdPattern = new(
        "^[a-z0-9][a-z0-9-]{0,47}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static string Export(IEnumerable<GameProfile> profiles)
    {
        var file = new ProfileFile
        {
            FormatVersion = CurrentFormatVersion,
            Profiles = profiles.Select(profile => new ProfileDto
            {
                Id = profile.Id,
                Name = profile.Name,
                Description = profile.Description,
                TweakIds = profile.TweakIds.ToList(),
                Note = profile.Note
            }).ToList()
        };
        return JsonSerializer.Serialize(file, JsonOptions);
    }

    public static IReadOnlyList<GameProfile> ParseImport(string json, IReadOnlyList<TweakItem> catalog)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Файл пуст.");
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
            throw new InvalidDataException($"Файл больше допустимых {MaxFileBytes / 1024} КБ.");

        ProfileFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ProfileFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Файл не является корректным JSON профилей SonicBoost: " + ex.Message, ex);
        }

        if (file is null)
            throw new InvalidDataException("Файл не содержит документа профилей.");
        if (file.FormatVersion != CurrentFormatVersion)
            throw new InvalidDataException(
                $"Поддерживается только версия формата {CurrentFormatVersion}, получена {file.FormatVersion}.");
        if (file.Profiles is null || file.Profiles.Count == 0)
            throw new InvalidDataException("Файл не содержит ни одного профиля.");
        if (file.Profiles.Count > 100)
            throw new InvalidDataException("В одном файле допускается не более 100 профилей.");

        var byId = catalog.ToDictionary(tweak => tweak.Id, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<GameProfile>();
        var errors = new List<string>();

        for (var index = 0; index < file.Profiles.Count; index++)
        {
            var dto = file.Profiles[index];
            var label = $"Профиль №{index + 1}";
            if (dto is null)
            {
                errors.Add($"{label}: пустая запись.");
                continue;
            }

            var id = (dto.Id ?? "").Trim().ToLowerInvariant();
            var name = (dto.Name ?? "").Trim();
            var description = (dto.Description ?? "").Trim();
            var note = (dto.Note ?? "").Trim();
            if (!string.IsNullOrEmpty(name))
                label = $"Профиль «{name}»";

            if (!IdPattern.IsMatch(id))
                errors.Add($"{label}: id должен состоять из латинских строчных букв, цифр и дефисов (до 48 символов).");
            else if (!ids.Add(id))
                errors.Add($"{label}: id «{id}» встречается в файле несколько раз.");
            if (name.Length == 0 || name.Length > 64)
                errors.Add($"{label}: название должно быть от 1 до 64 символов.");
            if (description.Length == 0 || description.Length > 600)
                errors.Add($"{label}: описание должно быть от 1 до 600 символов.");
            if (note.Length > 1200)
                errors.Add($"{label}: примечание не должно превышать 1200 символов.");
            if (dto.TweakIds is null || dto.TweakIds.Count == 0)
            {
                errors.Add($"{label}: список настроек пуст.");
                continue;
            }
            if (dto.TweakIds.Count > 24)
            {
                errors.Add($"{label}: в профиле допускается не более 24 настроек.");
                continue;
            }

            var tweakIds = new List<string>();
            foreach (var rawTweakId in dto.TweakIds)
            {
                var tweakId = (rawTweakId ?? "").Trim();
                if (!byId.TryGetValue(tweakId, out var tweak))
                {
                    errors.Add($"{label}: неизвестная настройка «{tweakId}».");
                    continue;
                }
                if (tweak.Risk == TweakRisk.Advanced)
                {
                    errors.Add($"{label}: настройка «{tweak.Name}» расширенная и не допускается в профиль.");
                    continue;
                }
                if (!tweakIds.Contains(tweakId, StringComparer.Ordinal))
                    tweakIds.Add(tweakId);
            }
            if (tweakIds.Count == 0)
                continue;

            result.Add(new GameProfile(id, name, description, tweakIds, note));
        }

        if (errors.Count > 0)
            throw new InvalidDataException("Проверка не пройдена:\n• " + string.Join("\n• ", errors.Take(12)) +
                                           (errors.Count > 12 ? $"\n… и ещё {errors.Count - 12}." : ""));
        return result;
    }

    private sealed class ProfileFile
    {
        public int FormatVersion { get; set; }
        public List<ProfileDto>? Profiles { get; set; }
    }

    private sealed class ProfileDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public List<string>? TweakIds { get; set; }
        public string? Note { get; set; }
    }
}

public sealed class GameProfileStore
{
    public const string FileName = "profiles.json";
    private readonly string _path;

    public GameProfileStore() : this(AppPaths.ProfilesDirectory)
    {
    }

    public GameProfileStore(string directory)
    {
        _path = Path.Combine(directory, FileName);
    }

    public string FilePath => _path;

    public IReadOnlyList<GameProfile> Load(IReadOnlyList<TweakItem> catalog)
    {
        if (!File.Exists(_path))
            return [];
        var info = new FileInfo(_path);
        if (info.Length > GameProfileTransfer.MaxFileBytes)
            throw new InvalidDataException("Сохранённый файл профилей превышает допустимый размер.");
        return GameProfileTransfer.ParseImport(File.ReadAllText(_path, Encoding.UTF8), catalog);
    }

    public void Save(IEnumerable<GameProfile> profiles, IReadOnlyList<TweakItem> catalog)
    {
        var list = profiles.ToList();
        var json = GameProfileTransfer.Export(list);
        _ = GameProfileTransfer.ParseImport(json, catalog);
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            File.Move(temporary, _path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
