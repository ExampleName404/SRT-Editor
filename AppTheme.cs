using System.Collections;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;

namespace SrtEditor;

internal sealed record AppThemeInfo(
    string Id,
    string DisplayName,
    string Description,
    string ResourceFile,
    bool IsDark,
    bool UseGlassBackdrop,
    Color WindowFallbackColor,
    string? CustomFilePath = null)
{
    public bool IsCustom => CustomFilePath is not null;
}

internal static class AppTheme
{
    private const string ThemeMarkerKey = "__SrtEditorThemeMarker";

    private static readonly JsonSerializerOptions TemplateJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] TemplateColorKeys =
    [
        "Canvas",
        "Surface",
        "Field",
        "Card",
        "CardSelected",
        "Line",
        "LineHover",
        "Ink",
        "Muted",
        "Subtle",
        "Accent",
        "AccentHover",
        "Success",
        "Warning",
        "Error"
    ];

    public static readonly AppThemeInfo LiquidGlass = new(
        "liquid-glass",
        "Liquid Glass (тёмное стекло)",
        "Полупрозрачное тёмное стекло с эффектом Acrylic и мягким фоновым свечением.",
        "Theme.LiquidGlass.xaml",
        IsDark: true,
        UseGlassBackdrop: true,
        Color.FromRgb(10, 9, 12));

    public static readonly AppThemeInfo GraphiteDark = new(
        "graphite-dark",
        "Graphite Dark (классическая тёмная)",
        "Спокойный матовый тёмный интерфейс без прозрачности и бликов, в стиле VS Code.",
        "Theme.GraphiteDark.xaml",
        IsDark: true,
        UseGlassBackdrop: false,
        Color.FromRgb(30, 30, 30));

    public static readonly AppThemeInfo PaperLight = new(
        "paper-light",
        "Paper Light (светлая)",
        "Чистая светлая тема с чётким контрастом для работы при дневном освещении.",
        "Theme.PaperLight.xaml",
        IsDark: false,
        UseGlassBackdrop: false,
        Color.FromRgb(238, 241, 245));

    public static readonly AppThemeInfo WarmSlate = new(
        "warm-slate",
        "Warm Coffee (кофейная)",
        "Тёплый кофейный эспрессо с мягкими терракотово-коралловыми акцентами.",
        "Theme.WarmSlate.xaml",
        IsDark: true,
        UseGlassBackdrop: false,
        Color.FromRgb(32, 31, 29));

    public static readonly AppThemeInfo HighContrast = new(
        "high-contrast",
        "High Contrast (высокий контраст)",
        "Максимальный контраст текста, рамок и выделений для лучшей читаемости.",
        "Theme.HighContrast.xaml",
        IsDark: true,
        UseGlassBackdrop: false,
        Color.FromRgb(0, 0, 0));

    public static AppThemeInfo Default => LiquidGlass;

    public static IReadOnlyList<AppThemeInfo> BuiltInCatalog { get; } = Array.AsReadOnly(
    [
        LiquidGlass,
        GraphiteDark,
        PaperLight,
        WarmSlate,
        HighContrast
    ]);

    private static IReadOnlyList<AppThemeInfo> catalog = BuiltInCatalog;

    public static IReadOnlyList<AppThemeInfo> Catalog => catalog;

    public static AppThemeInfo Current { get; private set; } = Default;

    public static event Action<AppThemeInfo>? Changed;

    public static IReadOnlyList<string> ReloadCatalog()
    {
        var items = new List<AppThemeInfo>(BuiltInCatalog);
        var skipped = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string directory = AppPaths.ThemesDirectory;
        if (Directory.Exists(directory))
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                files = [];
            }

            foreach (string file in files)
            {
                if (TryParseCustomThemeFile(file, out var info, out _) && seenIds.Add(info.Id))
                    items.Add(info);
                else
                    skipped.Add(Path.GetFileName(file));
            }
        }

        catalog = Array.AsReadOnly(items.ToArray());
        return skipped;
    }

    public static AppThemeInfo Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return Default;

        string trimmed = id.Trim();
        if (FindBuiltIn(trimmed) is { } builtIn)
            return builtIn;

        foreach (var theme in catalog)
        {
            if (string.Equals(theme.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                return theme;
        }

        if (trimmed.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            ReloadCatalog();
            foreach (var theme in catalog)
            {
                if (string.Equals(theme.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                    return theme;
            }
        }

        return Default;
    }

    public static ResourceDictionary LoadDictionary(AppThemeInfo theme)
    {
        if (!theme.IsCustom)
            return LoadBuiltInDictionary(theme);

        if (theme.CustomFilePath is not { } filePath ||
            !TryParseCustomThemeFile(filePath, out _, out var root))
        {
            var fallback = LoadBuiltInDictionary(Default);
            fallback[ThemeMarkerKey] = theme.Id;
            return fallback;
        }

        var baseTheme = FindBuiltIn(ReadString(root, "base")) ?? WarmSlate;
        bool useGlassBackdrop = ReadBool(root, "useGlassBackdrop") ?? baseTheme.UseGlassBackdrop;

        var baseDict = LoadBuiltInDictionary(baseTheme);
        var dict = new ResourceDictionary();
        foreach (DictionaryEntry entry in baseDict)
            dict[entry.Key] = entry.Value;

        dict["AmbientGlowVisibility"] = useGlassBackdrop ? Visibility.Visible : Visibility.Collapsed;

        var keyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (object key in baseDict.Keys)
        {
            if (key is string str)
                keyMap[str] = str;
        }

        var explicitColors = new Dictionary<string, Color>(StringComparer.Ordinal);
        if (root["colors"] is JsonObject colorsObj)
        {
            foreach (var kv in colorsObj)
            {
                if (!keyMap.TryGetValue(kv.Key, out string? targetKey))
                    continue;

                if (kv.Value is JsonValue val && val.TryGetValue<string>(out string? hex) &&
                    TryParseHexColor(hex, out Color color))
                {
                    explicitColors[targetKey] = color;
                }
            }
        }

        ApplyDerivedOverrides(dict, explicitColors, useGlassBackdrop);

        foreach (var kv in explicitColors)
            dict[kv.Key] = MakeFrozenBrush(kv.Value);

        dict[ThemeMarkerKey] = theme.Id;
        return dict;
    }

    public static AppThemeInfo Apply(string? themeId)
    {
        var theme = Find(themeId);
        if (Application.Current is { } app)
        {
            var merged = app.Resources.MergedDictionaries;
            var dictionary = LoadDictionary(theme);
            int existingIndex = -1;
            for (int index = 0; index < merged.Count; index++)
            {
                if (IsThemeDictionary(merged[index]))
                {
                    existingIndex = index;
                    break;
                }
            }

            if (existingIndex >= 0)
                merged[existingIndex] = dictionary;
            else
                merged.Insert(0, dictionary);
        }

        Current = theme;

        if (Application.Current is { } currentApp)
        {
            foreach (var window in currentApp.Windows.OfType<Window>())
                LiquidGlassWindow.ApplyTheme(window, theme);
        }

        Changed?.Invoke(theme);
        return theme;
    }

    public static void EnsureThemesGuideFile()
    {
        string directory = AppPaths.ThemesDirectory;
        Directory.CreateDirectory(directory);
        string guidePath = Path.Combine(directory, "README.txt");
        if (File.Exists(guidePath))
            return;

        const string guide = """
            SRT Editor — Пользовательские темы (JSON)
            =========================================

            Любой файл *.json в этой папке автоматически появляется в выпадающем списке
            «Настройки → Интерфейс → Тема оформления».

            Быстрый старт:
            1. Нажмите «Создать свою тему» в настройках (или скопируйте и переименуйте любой .json).
            2. Откройте созданный файл в Блокноте / VS Code и отредактируйте цвета в формате #RRGGBB или #AARRGGBB.
            3. Сохраните файл и нажмите «Обновить список» в окне настроек — тема обновится сразу без перезапуска!

            Основные поля JSON:
              "name":             Название темы в списке
              "description":      Краткое описание под списком
              "base":             Базовая тема: "liquid-glass", "graphite-dark", "paper-light", "warm-slate", "high-contrast"
              "isDark":           true (тёмная шапка/волна) или false (светлая)
              "useGlassBackdrop": true (Acrylic-стекло Win11) или false (матовый фон)
              "colors":           Переопределяемые токены цветов

            Основные ключи в "colors":
              Canvas        — главный фон окна
              Surface       — панели и карточки разделов
              Field         — поля ввода, список субтитров, фон предпросмотра
              Card          — карточки субтитров
              CardSelected  — выбранный блок субтитров
              Line          — обычные границы и разделители
              LineHover     — границы при наведении
              Ink           — основной цвет текста
              Muted         — вторичный текст и подписи
              Subtle        — приглушённый текст / разделители
              Accent        — главный акцент (кнопки, бегунки, активный ползунок)
              AccentHover   — акцент при наведении
              Success / Warning / Error — статусные цвета

            Примечание: изменение Canvas, Surface, Field, Line, LineHover, Accent и AccentHover
            автоматически подстраивает кнопки, ползунки, рамки меню и подсветку прогресса,
            если те не заданы явно в "colors".
            """;

        File.WriteAllText(guidePath, guide.ReplaceLineEndings("\r\n"), Encoding.UTF8);
    }

    public static (AppThemeInfo Theme, string FilePath) CreateTemplateTheme(AppThemeInfo? sourceTheme = null)
    {
        EnsureThemesGuideFile();

        var baseTheme = sourceTheme is { IsCustom: false } ? sourceTheme : WarmSlate;
        var baseDict = LoadBuiltInDictionary(baseTheme);

        var colorsObj = new JsonObject();
        foreach (string key in TemplateColorKeys)
        {
            if (TryExtractColor(baseDict[key], out Color color))
                colorsObj[key] = FormatHexColor(color);
        }

        string filePath = PickNextCustomFilePath(AppPaths.ThemesDirectory, "my-theme");
        string fileStem = Path.GetFileNameWithoutExtension(filePath);
        string suffix = fileStem.Equals("my-theme", StringComparison.OrdinalIgnoreCase)
            ? ""
            : " " + fileStem["my-theme-".Length..];

        var root = new JsonObject
        {
            ["name"] = $"Моя тема{suffix}",
            ["description"] = $"Своя тема на базе {baseTheme.DisplayName}",
            ["base"] = baseTheme.Id,
            ["isDark"] = baseTheme.IsDark,
            ["useGlassBackdrop"] = baseTheme.UseGlassBackdrop,
            ["colors"] = colorsObj
        };

        File.WriteAllText(filePath, root.ToJsonString(TemplateJsonOptions), Encoding.UTF8);
        ReloadCatalog();

        string id = $"custom:{fileStem.ToLowerInvariant()}";
        return (Find(id), filePath);
    }

    internal static bool IsThemeDictionary(ResourceDictionary dictionary) =>
        dictionary.Contains(ThemeMarkerKey) ||
        (dictionary.Source?.OriginalString is { } source &&
         source.Contains("Themes/Theme.", StringComparison.OrdinalIgnoreCase));

    private static AppThemeInfo? FindBuiltIn(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        string trimmed = id.Trim();
        foreach (var theme in BuiltInCatalog)
        {
            if (string.Equals(theme.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                return theme;
        }

        return null;
    }

    private static ResourceDictionary LoadBuiltInDictionary(AppThemeInfo theme) =>
        new() { Source = new Uri($"/SrtEditor;component/Themes/{theme.ResourceFile}", UriKind.Relative) };

    private static bool TryParseCustomThemeFile(string filePath, out AppThemeInfo info, out JsonObject root)
    {
        info = Default;
        root = null!;

        try
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(stem))
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (JsonNode.Parse(stream) is not JsonObject parsed)
                return false;

            root = parsed;
            string id = $"custom:{stem.ToLowerInvariant()}";
            string rawName = ReadString(parsed, "name") ?? stem;
            string displayName = rawName.Contains("своя", StringComparison.OrdinalIgnoreCase)
                ? rawName
                : $"{rawName} (своя)";
            string description = ReadString(parsed, "description")
                ?? $"Пользовательская тема ({Path.GetFileName(filePath)})";

            var baseTheme = FindBuiltIn(ReadString(parsed, "base")) ?? WarmSlate;
            bool isDark = ReadBool(parsed, "isDark") ?? baseTheme.IsDark;
            bool useGlass = ReadBool(parsed, "useGlassBackdrop") ?? baseTheme.UseGlassBackdrop;

            Color fallbackColor = baseTheme.WindowFallbackColor;
            if (parsed["colors"] is JsonObject colors && TryReadColorCaseInsensitive(colors, "Canvas", out Color customCanvas))
                fallbackColor = customCanvas;

            info = new AppThemeInfo(id, displayName, description, "", isDark, useGlass, fallbackColor, Path.GetFullPath(filePath));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static void ApplyDerivedOverrides(ResourceDictionary dict, Dictionary<string, Color> explicitColors, bool useGlassBackdrop)
    {
        if (!useGlassBackdrop && explicitColors.TryGetValue("Canvas", out Color canvas))
            dict["GlassWindowBackdrop"] = MakeFrozenBrush(canvas);

        if (explicitColors.TryGetValue("Surface", out Color surface))
        {
            var surfaceBrush = MakeFrozenBrush(surface);
            dict["GlassDockSurface"] = surfaceBrush;
            dict["GlassPopupSurface"] = surfaceBrush;
            dict["GlassChromeFill"] = surfaceBrush;
        }

        if (explicitColors.TryGetValue("Field", out Color field))
            dict["GlassPillTrack"] = MakeFrozenBrush(field);

        if (explicitColors.TryGetValue("Line", out Color line))
        {
            var lineBrush = MakeFrozenBrush(line);
            dict["GlassChromeBorder"] = lineBrush;
            dict["GlassSpecularRim"] = lineBrush;
            dict["SplitterGuide"] = lineBrush;
            dict["WaveHeaderDividerBrush"] = lineBrush;
        }

        if (explicitColors.TryGetValue("LineHover", out Color lineHover))
            dict["GlassSpecularRimHover"] = MakeFrozenBrush(lineHover);

        if (explicitColors.TryGetValue("Accent", out Color accent))
        {
            var accentBrush = MakeFrozenBrush(accent);
            dict["PrimaryGlassFill"] = accentBrush;
            dict["PrimaryGlassRim"] = accentBrush;
            dict["Selection"] = MakeFrozenBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
            dict["WavePlayedBrush"] = MakeFrozenBrush(Color.FromArgb(50, accent.R, accent.G, accent.B));

            Color glowPeak = explicitColors.TryGetValue("AccentHover", out Color hover)
                ? hover
                : BlendColor(accent, Colors.White, 0.28);
            var progressGlow = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0),
                    new GradientStop(glowPeak, 0.5),
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1)
                ]
            };
            progressGlow.Freeze();
            dict["ProgressGlowBrush"] = progressGlow;

            Color hoverFill = explicitColors.TryGetValue("AccentHover", out Color explicitHover)
                ? explicitHover
                : BlendColor(accent, Colors.White, 0.16);
            dict["PrimaryGlassHoverFill"] = MakeFrozenBrush(hoverFill);
        }
        else if (explicitColors.TryGetValue("AccentHover", out Color accentHover))
        {
            dict["PrimaryGlassHoverFill"] = MakeFrozenBrush(accentHover);
        }
    }

    private static string PickNextCustomFilePath(string directory, string baseName)
    {
        string first = Path.Combine(directory, baseName + ".json");
        if (!File.Exists(first))
            return first;

        for (int index = 2; index < 1000; index++)
        {
            string candidate = Path.Combine(directory, $"{baseName}-{index}.json");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(directory, $"{baseName}-{Guid.NewGuid():N}.json");
    }

    private static string? ReadString(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    private static bool? ReadBool(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<bool>(out bool flag)
            ? flag
            : null;

    private static bool TryReadColorCaseInsensitive(JsonObject colors, string key, out Color color)
    {
        color = default;
        foreach (var kv in colors)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) &&
                kv.Value is JsonValue value && value.TryGetValue<string>(out string? hex))
                return TryParseHexColor(hex, out color);
        }

        return false;
    }

    private static bool TryParseHexColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        if (!trimmed.StartsWith('#'))
            return false;

        try
        {
            if (ColorConverter.ConvertFromString(trimmed) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch (FormatException)
        {
        }

        return false;
    }

    private static bool TryExtractColor(object? resource, out Color color)
    {
        switch (resource)
        {
            case SolidColorBrush solid:
                color = solid.Color;
                return true;
            case GradientBrush gradient when gradient.GradientStops.Count > 0:
                color = gradient.GradientStops[0].Color;
                return true;
            default:
                color = default;
                return false;
        }
    }

    private static string FormatHexColor(Color color) =>
        color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static SolidColorBrush MakeFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color BlendColor(Color a, Color b, double amount) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * amount),
        (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));
}
