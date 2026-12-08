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
    string? CustomFilePath = null,
    bool IsBuiltInCustomSlot = false)
{
    public bool IsCustom => CustomFilePath is not null || IsBuiltInCustomSlot;
}

internal sealed record ThemeColorSlot(string Key, string Label, string Group, string Hint);

internal sealed record CustomThemeData(
    string Name,
    string Description,
    string BaseThemeId,
    bool IsDark,
    bool UseGlassBackdrop,
    Dictionary<string, Color> ExplicitColors);

internal static class AppTheme
{
    public const string CustomizableId = "custom";

    private const string ThemeMarkerKey = "__SrtEditorThemeMarker";
    private const string CustomizableDisplayName = "Настраиваемая (свои цвета)";
    private const string CustomizableDefaultDescription =
        "Собственная палитра с настройкой цветов и параметров прямо в интерфейсе.";

    private static readonly JsonSerializerOptions TemplateJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string CustomizableFilePath => Path.Combine(AppPaths.ThemesDirectory, "custom.json");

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

    public static IReadOnlyList<ThemeColorSlot> EditableColorSlots { get; } = Array.AsReadOnly(
    [
        new ThemeColorSlot("Canvas", "Фон окна", "Фон и поверхности", "Общий фон всех окон редактора"),
        new ThemeColorSlot("Surface", "Панели и карточки", "Фон и поверхности", "Фон блоков настроек, боковых панелей и меню"),
        new ThemeColorSlot("Field", "Поля ввода", "Фон и поверхности", "Фон полей таймкодов, текста озвучки и списков"),
        new ThemeColorSlot("Card", "Карточка субтитра", "Фон и поверхности", "Фон обычной строки в списке субтитров"),
        new ThemeColorSlot("CardSelected", "Выбранный субтитр", "Фон и поверхности", "Фон активной выбранной строки субтитра"),
        new ThemeColorSlot("WaveSignalBrush", "Волна аудио", "Фон и поверхности", "Цвет звуковой волны на шкале аудиоплеера"),

        new ThemeColorSlot("Ink", "Основной текст", "Текст и границы", "Главный цвет текста субтитров, заголовков и кнопок"),
        new ThemeColorSlot("Muted", "Вторичный текст", "Текст и границы", "Подписи, пояснения и неактивные заголовки"),
        new ThemeColorSlot("Subtle", "Приглушённый текст", "Текст и границы", "Разделители времени и второстепенные пометки"),
        new ThemeColorSlot("Line", "Границы и линии", "Текст и границы", "Рамки полей, разделители панелей и карточек"),
        new ThemeColorSlot("LineHover", "Границы при наведении", "Текст и границы", "Подсветка рамок и бегунков прокрутки при наведении"),

        new ThemeColorSlot("Accent", "Главный акцент", "Акцент и статусы", "Основные кнопки, активный ползунок и фокус ввода"),
        new ThemeColorSlot("AccentHover", "Акцент при наведении", "Акцент и статусы", "Подсветка акцентных кнопок, ссылок и курсора"),
        new ThemeColorSlot("Success", "Успех", "Акцент и статусы", "Статусы успешного сохранения и готовности"),
        new ThemeColorSlot("Warning", "Предупреждение", "Акцент и статусы", "Предупреждения и маркеры внимания"),
        new ThemeColorSlot("Error", "Ошибка / удаление", "Акцент и статусы", "Ошибки, пересечения таймингов и опасные действия")
    ]);

    private static readonly IReadOnlyDictionary<string, double> LiquidGlassMinAlpha =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["GlassWindowBackdrop"] = 0.15,
            ["Surface"] = 0.26,
            ["GlassDockSurface"] = 0.28,
            ["Field"] = 0.34,
            ["Card"] = 0.30,
            ["GlassPillTrack"] = 0.16,
            ["GlassPopupSurface"] = 0.80
        };

    private static IReadOnlyList<AppThemeInfo> catalog = BuildInitialCatalog();

    public static IReadOnlyList<AppThemeInfo> Catalog => catalog;

    public static AppThemeInfo Current { get; private set; } = Default;

    public static double GlassTransparency { get; private set; } = EditorPreferences.DefaultGlassTransparency;

    public static event Action<AppThemeInfo>? Changed;

    public static bool IsCustomizable(AppThemeInfo theme) =>
        string.Equals(theme.Id, CustomizableId, StringComparison.OrdinalIgnoreCase);

    public static bool HasSavedCustomizableTheme() => File.Exists(CustomizableFilePath);

    public static IReadOnlyList<string> ReloadCatalog()
    {
        var items = new List<AppThemeInfo>(BuiltInCatalog);
        var skipped = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string directory = AppPaths.ThemesDirectory;
        string customFilePath = Path.Combine(directory, "custom.json");
        bool customSkipped = false;

        if (File.Exists(customFilePath))
        {
            if (TryParseCustomThemeFile(customFilePath, out var parsedCustom, out _))
                items.Add(parsedCustom);
            else
            {
                customSkipped = true;
                skipped.Add(Path.GetFileName(customFilePath));
            }
        }

        if (!items.Any(t => string.Equals(t.Id, CustomizableId, StringComparison.OrdinalIgnoreCase)))
            items.Add(CreateDefaultCustomizableSlot(customFilePath, customSkipped));

        seenIds.Add(CustomizableId);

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
                if (string.Equals(Path.GetFileName(file), "custom.json", StringComparison.OrdinalIgnoreCase))
                    continue;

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

        if (string.Equals(trimmed, CustomizableId, StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            ReloadCatalog();
        }

        foreach (var theme in catalog)
        {
            if (string.Equals(theme.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                return theme;
        }

        return Default;
    }

    public static CustomThemeData LoadCustomData(AppThemeInfo theme, AppThemeInfo? fallbackSeed = null)
    {
        var seed = fallbackSeed is { IsCustom: false } ? fallbackSeed : Default;

        if (theme.CustomFilePath is { } filePath &&
            TryParseCustomThemeFile(filePath, out var parsedInfo, out var root))
        {
            var baseTheme = FindBuiltIn(ReadString(root, "base")) ?? (IsCustomizable(parsedInfo) ? Default : WarmSlate);
            var baseDict = LoadBuiltInDictionary(baseTheme);
            var keyMap = BuildKeyMap(baseDict);

            var explicitColors = new Dictionary<string, Color>(StringComparer.Ordinal);
            if (root["colors"] is JsonObject colorsObj)
            {
                foreach (var kv in colorsObj)
                {
                    if (!keyMap.TryGetValue(kv.Key, out string? targetKey))
                        continue;

                    if (kv.Value is JsonValue value && value.TryGetValue<string>(out string? hex) &&
                        TryParseHexColor(hex, out Color color))
                    {
                        explicitColors[targetKey] = color;
                    }
                }
            }

            return new CustomThemeData(
                ReadString(root, "name") ?? (IsCustomizable(parsedInfo) ? "Настраиваемая" : parsedInfo.DisplayName),
                ReadString(root, "description") ?? parsedInfo.Description,
                baseTheme.Id,
                ReadBool(root, "isDark") ?? baseTheme.IsDark,
                ReadBool(root, "useGlassBackdrop") ?? baseTheme.UseGlassBackdrop,
                explicitColors);
        }

        return new CustomThemeData(
            IsCustomizable(theme) ? "Настраиваемая" : theme.DisplayName,
            IsCustomizable(theme) ? $"Своя палитра на базе {seed.DisplayName}." : theme.Description,
            seed.Id,
            seed.IsDark,
            seed.UseGlassBackdrop,
            new Dictionary<string, Color>(StringComparer.Ordinal));
    }

    public static Dictionary<string, Color> ResolveEditableColors(
        CustomThemeData data,
        out Dictionary<string, Color> baseColors)
    {
        var baseTheme = FindBuiltIn(data.BaseThemeId) ?? Default;
        var baseDict = LoadBuiltInDictionary(baseTheme);
        var effectiveDict = BuildCustomDictionary(data, CustomizableId);

        baseColors = new Dictionary<string, Color>(StringComparer.Ordinal);
        var effectiveColors = new Dictionary<string, Color>(StringComparer.Ordinal);

        foreach (var slot in EditableColorSlots)
        {
            if (TryExtractColor(baseDict[slot.Key], out Color baseColor))
                baseColors[slot.Key] = baseColor;

            if (TryExtractColor(effectiveDict[slot.Key], out Color effectiveColor))
                effectiveColors[slot.Key] = effectiveColor;
            else if (baseColors.TryGetValue(slot.Key, out Color fallbackColor))
                effectiveColors[slot.Key] = fallbackColor;
        }

        return effectiveColors;
    }

    public static AppThemeInfo EnsureCustomizableInitialized(AppThemeInfo seedTheme)
    {
        if (HasSavedCustomizableTheme())
            return Find(CustomizableId);

        CustomThemeData initialData;
        if (seedTheme.IsCustom)
        {
            var effectiveSeed = IsCustomizable(seedTheme) ? Default : seedTheme;
            var sourceData = LoadCustomData(effectiveSeed, Default);
            var baseTheme = FindBuiltIn(sourceData.BaseThemeId) ?? Default;
            initialData = new CustomThemeData(
                "Настраиваемая",
                $"Своя палитра на базе {baseTheme.DisplayName}.",
                baseTheme.Id,
                sourceData.IsDark,
                sourceData.UseGlassBackdrop,
                new Dictionary<string, Color>(sourceData.ExplicitColors, StringComparer.Ordinal));
        }
        else
        {
            initialData = new CustomThemeData(
                "Настраиваемая",
                $"Своя палитра на базе {seedTheme.DisplayName}.",
                seedTheme.Id,
                seedTheme.IsDark,
                seedTheme.UseGlassBackdrop,
                new Dictionary<string, Color>(StringComparer.Ordinal));
        }

        WriteCustomThemeFile(CustomizableFilePath, initialData);
        ReloadCatalog();
        return Find(CustomizableId);
    }

    public static AppThemeInfo SaveCustomData(AppThemeInfo theme, CustomThemeData data)
    {
        var baseTheme = FindBuiltIn(data.BaseThemeId) ?? Default;
        string targetPath = theme.CustomFilePath ?? CustomizableFilePath;
        bool isCustomizableSlot = IsCustomizable(theme);

        string name = string.IsNullOrWhiteSpace(data.Name)
            ? (isCustomizableSlot ? "Настраиваемая" : Path.GetFileNameWithoutExtension(targetPath))
            : data.Name.Trim();

        string description = isCustomizableSlot
            ? $"Своя палитра на базе {baseTheme.DisplayName}."
            : (string.IsNullOrWhiteSpace(data.Description)
                ? $"Своя палитра на базе {baseTheme.DisplayName}."
                : data.Description.Trim());

        var normalizedData = data with
        {
            Name = name,
            Description = description,
            BaseThemeId = baseTheme.Id
        };

        WriteCustomThemeFile(targetPath, normalizedData);
        ReloadCatalog();
        return Apply(theme.Id);
    }

    public static AppThemeInfo PreviewCustomData(AppThemeInfo theme, CustomThemeData data)
    {
        var baseTheme = FindBuiltIn(data.BaseThemeId) ?? Default;
        Color fallbackColor = data.ExplicitColors.TryGetValue("Canvas", out Color customCanvas)
            ? Color.FromRgb(customCanvas.R, customCanvas.G, customCanvas.B)
            : baseTheme.WindowFallbackColor;

        var previewInfo = theme with
        {
            IsDark = data.IsDark,
            UseGlassBackdrop = data.UseGlassBackdrop,
            WindowFallbackColor = fallbackColor,
            Description = IsCustomizable(theme)
                ? $"Своя палитра на базе {baseTheme.DisplayName}."
                : data.Description
        };

        var previous = Current;
        var dictionary = BuildCustomDictionary(data, theme.Id);
        InstallMergedThemeDictionary(dictionary);
        Current = previewInfo;

        bool chromeChanged =
            previous.IsDark != previewInfo.IsDark ||
            previous.UseGlassBackdrop != previewInfo.UseGlassBackdrop ||
            previous.WindowFallbackColor != previewInfo.WindowFallbackColor;

        if (chromeChanged && Application.Current is { } currentApp)
        {
            foreach (var window in currentApp.Windows.OfType<Window>())
                LiquidGlassWindow.ApplyTheme(window, previewInfo);
        }

        Changed?.Invoke(previewInfo);
        return previewInfo;
    }

    public static AppThemeInfo ResetCustomTheme(AppThemeInfo theme, AppThemeInfo baseTheme)
    {
        var resolvedBase = baseTheme.IsCustom ? Default : baseTheme;
        var currentData = LoadCustomData(theme, resolvedBase);
        var cleanData = new CustomThemeData(
            IsCustomizable(theme) ? "Настраиваемая" : currentData.Name,
            $"Своя палитра на базе {resolvedBase.DisplayName}.",
            resolvedBase.Id,
            resolvedBase.IsDark,
            resolvedBase.UseGlassBackdrop,
            new Dictionary<string, Color>(StringComparer.Ordinal));

        return SaveCustomData(theme, cleanData);
    }

    public static ResourceDictionary LoadDictionary(AppThemeInfo theme)
    {
        if (!theme.IsCustom)
        {
            var builtIn = LoadBuiltInDictionary(theme);
            if (theme == LiquidGlass &&
                Math.Abs(GlassTransparency - EditorPreferences.DefaultGlassTransparency) >= 0.001)
            {
                return BuildScaledLiquidGlassDictionary(builtIn, GlassTransparency);
            }

            return builtIn;
        }

        if (theme.CustomFilePath is not { } filePath ||
            !TryParseCustomThemeFile(filePath, out _, out _))
        {
            var fallback = LoadBuiltInDictionary(Default);
            fallback[ThemeMarkerKey] = theme.Id;
            return fallback;
        }

        var data = LoadCustomData(theme, Default);
        return BuildCustomDictionary(data, theme.Id);
    }

    public static void SetGlassTransparency(double transparency, bool applyIfActive = true)
    {
        double clamped = double.IsFinite(transparency)
            ? Math.Clamp(transparency, 0.0, 1.0)
            : EditorPreferences.DefaultGlassTransparency;
        GlassTransparency = Math.Round(clamped, 2);

        if (applyIfActive && Current == LiquidGlass)
            InstallMergedThemeDictionary(LoadDictionary(LiquidGlass));
    }

    internal static byte ScaleGlassAlpha(byte baseAlpha, double minAlphaAtMaxTransparency, double transparency)
    {
        double t = Math.Clamp(transparency, 0.0, 1.0);
        double baseRatio = baseAlpha / 255.0;
        double scaledRatio;

        if (t <= EditorPreferences.DefaultGlassTransparency)
        {
            double factor = t / EditorPreferences.DefaultGlassTransparency;
            scaledRatio = 1.0 + (baseRatio - 1.0) * factor;
        }
        else
        {
            double minRatio = Math.Min(baseRatio, minAlphaAtMaxTransparency);
            double factor = (t - EditorPreferences.DefaultGlassTransparency) / (1.0 - EditorPreferences.DefaultGlassTransparency);
            scaledRatio = baseRatio + (minRatio - baseRatio) * factor;
        }

        return (byte)Math.Clamp((int)Math.Round(scaledRatio * 255.0), 0, 255);
    }

    private static ResourceDictionary BuildScaledLiquidGlassDictionary(ResourceDictionary baseDict, double transparency)
    {
        var scaled = new ResourceDictionary();
        foreach (DictionaryEntry entry in baseDict)
            scaled[entry.Key] = entry.Value;

        foreach (var kv in LiquidGlassMinAlpha)
        {
            if (ScaleBrushAlpha(baseDict[kv.Key], kv.Value, transparency) is { } scaledBrush)
                scaled[kv.Key] = scaledBrush;
        }

        scaled[ThemeMarkerKey] = LiquidGlass.Id;
        return scaled;
    }

    private static Brush? ScaleBrushAlpha(object? resource, double minAlphaAtMaxTransparency, double transparency)
    {
        switch (resource)
        {
            case SolidColorBrush solid:
            {
                Color c = solid.Color;
                byte a = ScaleGlassAlpha(c.A, minAlphaAtMaxTransparency, transparency);
                var copy = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)) { Opacity = solid.Opacity };
                copy.Freeze();
                return copy;
            }
            case LinearGradientBrush linear:
            {
                var copy = new LinearGradientBrush
                {
                    StartPoint = linear.StartPoint,
                    EndPoint = linear.EndPoint,
                    MappingMode = linear.MappingMode,
                    SpreadMethod = linear.SpreadMethod,
                    ColorInterpolationMode = linear.ColorInterpolationMode,
                    Opacity = linear.Opacity
                };
                foreach (var stop in linear.GradientStops)
                {
                    Color c = stop.Color;
                    byte a = ScaleGlassAlpha(c.A, minAlphaAtMaxTransparency, transparency);
                    copy.GradientStops.Add(new GradientStop(Color.FromArgb(a, c.R, c.G, c.B), stop.Offset));
                }
                copy.Freeze();
                return copy;
            }
            default:
                return null;
        }
    }

    public static AppThemeInfo Apply(string? themeId)
    {
        var theme = Find(themeId);
        var dictionary = LoadDictionary(theme);
        InstallMergedThemeDictionary(dictionary);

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

        const string guide = """
            SRT Editor — Настраиваемая и пользовательские темы (JSON)
            ==========================================================

            1. Тема «Настраиваемая (свои цвета)» из списка тем сохраняется в файл custom.json
               и полностью редактируется прямо в окне «Настройки → Интерфейс» без сторонних редакторов.

            2. Любой дополнительный файл *.json в этой папке также автоматически появляется в списке тем
               и может редактироваться как вручную, так и во встроенной палитре интерфейса.

            Основные поля JSON:
              "name":             Название дополнительной темы в списке
              "description":      Краткое описание под списком
              "base":             Базовая тема: "liquid-glass", "graphite-dark", "paper-light", "warm-slate", "high-contrast"
              "isDark":           true (тёмная шапка/волна) или false (светлая)
              "useGlassBackdrop": true (Acrylic-стекло Win11) или false (матовый фон)
              "colors":           Переопределяемые токены цветов в формате #RRGGBB или #AARRGGBB

            Основные ключи в "colors":
              Canvas, Surface, Field, Card, CardSelected, WaveSignalBrush,
              Ink, Muted, Subtle, Line, LineHover,
              Accent, AccentHover, Success, Warning, Error
            """;

        string formatted = guide.ReplaceLineEndings("\r\n");
        if (File.Exists(guidePath))
        {
            try
            {
                if (string.Equals(File.ReadAllText(guidePath, Encoding.UTF8), formatted, StringComparison.Ordinal))
                    return;
            }
            catch (IOException)
            {
                return;
            }
        }

        File.WriteAllText(guidePath, formatted, Encoding.UTF8);
    }

    internal static bool IsThemeDictionary(ResourceDictionary dictionary) =>
        dictionary.Contains(ThemeMarkerKey) ||
        (dictionary.Source?.OriginalString is { } source &&
         source.Contains("Themes/Theme.", StringComparison.OrdinalIgnoreCase));

    internal static bool TryParseHexColor(string? text, out Color color)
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

    internal static string FormatHexColor(Color color) =>
        color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static IReadOnlyList<AppThemeInfo> BuildInitialCatalog() =>
        Array.AsReadOnly([.. BuiltInCatalog, CreateDefaultCustomizableSlot(CustomizableFilePath, customSkipped: false)]);

    private static AppThemeInfo CreateDefaultCustomizableSlot(string customFilePath, bool customSkipped) => new(
        CustomizableId,
        CustomizableDisplayName,
        customSkipped
            ? "Файл custom.json содержит ошибку JSON; временно используется палитра по умолчанию."
            : CustomizableDefaultDescription,
        "",
        Default.IsDark,
        Default.UseGlassBackdrop,
        Default.WindowFallbackColor,
        customFilePath,
        IsBuiltInCustomSlot: true);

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

    private static void InstallMergedThemeDictionary(ResourceDictionary dictionary)
    {
        if (Application.Current is not { } app)
            return;

        var merged = app.Resources.MergedDictionaries;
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

    private static ResourceDictionary BuildCustomDictionary(CustomThemeData data, string markerId)
    {
        var baseTheme = FindBuiltIn(data.BaseThemeId) ?? Default;
        var baseDict = LoadBuiltInDictionary(baseTheme);
        var dict = new ResourceDictionary();
        foreach (DictionaryEntry entry in baseDict)
            dict[entry.Key] = entry.Value;

        dict["AmbientGlowVisibility"] = data.UseGlassBackdrop ? Visibility.Visible : Visibility.Collapsed;

        var keyMap = BuildKeyMap(baseDict);
        var normalizedExplicit = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var kv in data.ExplicitColors)
        {
            if (keyMap.TryGetValue(kv.Key, out string? targetKey))
                normalizedExplicit[targetKey] = kv.Value;
        }

        ApplyDerivedOverrides(dict, normalizedExplicit, data.IsDark, data.UseGlassBackdrop);

        foreach (var kv in normalizedExplicit)
            dict[kv.Key] = MakeFrozenBrush(kv.Value);

        dict[ThemeMarkerKey] = markerId;
        return dict;
    }

    private static void WriteCustomThemeFile(string filePath, CustomThemeData data)
    {
        EnsureThemesGuideFile();

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var colorsObj = new JsonObject();
        var writtenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var slot in EditableColorSlots)
        {
            if (data.ExplicitColors.TryGetValue(slot.Key, out Color color) && writtenKeys.Add(slot.Key))
                colorsObj[slot.Key] = FormatHexColor(color);
        }

        foreach (var kv in data.ExplicitColors.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (writtenKeys.Add(kv.Key))
                colorsObj[kv.Key] = FormatHexColor(kv.Value);
        }

        var root = new JsonObject
        {
            ["name"] = data.Name,
            ["description"] = data.Description,
            ["base"] = data.BaseThemeId,
            ["isDark"] = data.IsDark,
            ["useGlassBackdrop"] = data.UseGlassBackdrop,
            ["colors"] = colorsObj
        };

        string tempPath = filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, root.ToJsonString(TemplateJsonOptions), Encoding.UTF8);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
            }
        }
    }

    private static bool TryParseCustomThemeFile(string filePath, out AppThemeInfo info, out JsonObject root)
    {
        info = Default;
        root = null!;

        if (!File.Exists(filePath))
            return false;

        try
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(stem))
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (JsonNode.Parse(stream) is not JsonObject parsed)
                return false;

            root = parsed;
            bool isCustomizableSlot = string.Equals(stem, "custom", StringComparison.OrdinalIgnoreCase);
            string id = isCustomizableSlot ? CustomizableId : $"custom:{stem.ToLowerInvariant()}";
            var baseTheme = FindBuiltIn(ReadString(parsed, "base")) ?? (isCustomizableSlot ? Default : WarmSlate);

            string displayName;
            if (isCustomizableSlot)
            {
                displayName = CustomizableDisplayName;
            }
            else
            {
                string rawName = ReadString(parsed, "name") ?? stem;
                displayName = rawName.Contains("своя", StringComparison.OrdinalIgnoreCase)
                    ? rawName
                    : $"{rawName} (своя)";
            }

            string description = ReadString(parsed, "description")
                ?? (isCustomizableSlot
                    ? $"Своя палитра на базе {baseTheme.DisplayName}."
                    : $"Пользовательская тема ({Path.GetFileName(filePath)})");

            bool isDark = ReadBool(parsed, "isDark") ?? baseTheme.IsDark;
            bool useGlass = ReadBool(parsed, "useGlassBackdrop") ?? baseTheme.UseGlassBackdrop;

            Color fallbackColor = baseTheme.WindowFallbackColor;
            if (parsed["colors"] is JsonObject colors && TryReadColorCaseInsensitive(colors, "Canvas", out Color customCanvas))
                fallbackColor = Color.FromRgb(customCanvas.R, customCanvas.G, customCanvas.B);

            info = new AppThemeInfo(
                id,
                displayName,
                description,
                "",
                isDark,
                useGlass,
                fallbackColor,
                Path.GetFullPath(filePath),
                isCustomizableSlot);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static Dictionary<string, string> BuildKeyMap(ResourceDictionary dictionary)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (object key in dictionary.Keys)
        {
            if (key is string str)
                map[str] = str;
        }

        return map;
    }

    private static void ApplyDerivedOverrides(
        ResourceDictionary dict,
        Dictionary<string, Color> explicitColors,
        bool isDark,
        bool useGlassBackdrop)
    {
        if (explicitColors.TryGetValue("Canvas", out Color canvas))
        {
            Color windowBackdrop = useGlassBackdrop && canvas.A == 255
                ? Color.FromArgb(0xC8, canvas.R, canvas.G, canvas.B)
                : canvas;
            dict["GlassWindowBackdrop"] = MakeFrozenBrush(windowBackdrop);
        }

        if (explicitColors.TryGetValue("Surface", out Color surface))
        {
            var surfaceBrush = MakeFrozenBrush(surface);
            dict["GlassDockSurface"] = surfaceBrush;
            dict["GlassChromeFill"] = surfaceBrush;
            dict["GlassPopupSurface"] = MakeFrozenBrush(useGlassBackdrop && surface.A < 238
                ? Color.FromArgb(242, surface.R, surface.G, surface.B)
                : surface);

            Color shiftTarget = RelativeLuminance(surface) > 0.62 ? Colors.Black : Colors.White;
            bool brightSurface = RelativeLuminance(surface) > 0.62;

            dict["GlassButtonFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, shiftTarget, brightSurface ? 0.04 : 0.08));
            dict["GlassButtonHoverFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, shiftTarget, brightSurface ? 0.09 : 0.16));
            dict["GlassButtonPressedFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, Colors.Black, brightSurface ? 0.14 : 0.22));
            dict["GlassActiveTabFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, Colors.White, brightSurface ? 0.45 : 0.11));
            dict["SubtleFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, shiftTarget, brightSurface ? 0.05 : 0.09));
            dict["ComboBadgeFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, shiftTarget, brightSurface ? 0.06 : 0.12));
            dict["ComboBadgeHoverFill"] = MakeFrozenBrush(BlendColorPreserveAlpha(surface, shiftTarget, brightSurface ? 0.12 : 0.20));
        }

        if (explicitColors.TryGetValue("Field", out Color field))
            dict["GlassPillTrack"] = MakeFrozenBrush(field);

        if (explicitColors.TryGetValue("CardSelected", out Color cardSelected))
            dict["MenuHoverFill"] = MakeFrozenBrush(cardSelected);

        if (explicitColors.TryGetValue("Line", out Color line))
        {
            var lineBrush = MakeFrozenBrush(line);
            dict["GlassChromeBorder"] = lineBrush;
            dict["GlassSpecularRim"] = lineBrush;
            dict["SplitterGuide"] = lineBrush;
            dict["WaveHeaderDividerBrush"] = lineBrush;
            dict["WaveLaneDividerBrush"] = MakeFrozenBrush(Color.FromArgb((byte)Math.Clamp(line.A * 0.72, 24, 255), line.R, line.G, line.B));
            dict["WaveCenterLineBrush"] = MakeFrozenBrush(Color.FromArgb((byte)Math.Clamp((int)line.A, 48, 255), line.R, line.G, line.B));
        }

        if (explicitColors.TryGetValue("LineHover", out Color lineHover))
        {
            var lineHoverBrush = MakeFrozenBrush(lineHover);
            dict["GlassSpecularRimHover"] = lineHoverBrush;
            dict["ScrollThumbFill"] = lineHoverBrush;
            dict["SplitterGripFill"] = lineHoverBrush;
        }

        if (explicitColors.TryGetValue("Ink", out Color ink))
        {
            dict["ActiveTabInk"] = MakeFrozenBrush(ink);
            dict["WavePlayheadBrush"] = MakeFrozenBrush(Color.FromRgb(ink.R, ink.G, ink.B));
        }

        if (explicitColors.TryGetValue("Accent", out Color accent))
        {
            var accentBrush = MakeFrozenBrush(accent);
            dict["PrimaryGlassFill"] = accentBrush;

            Color hoverColor = explicitColors.TryGetValue("AccentHover", out Color explicitHover)
                ? explicitHover
                : BlendColorPreserveAlpha(accent, Colors.White, 0.18);
            if (!explicitColors.ContainsKey("AccentHover"))
                dict["AccentHover"] = MakeFrozenBrush(hoverColor);

            dict["PrimaryGlassHoverFill"] = MakeFrozenBrush(hoverColor);
            dict["PrimaryGlassRim"] = MakeFrozenBrush(BlendColorPreserveAlpha(accent, Colors.White, 0.34));
            Color hoverRimColor = BlendColor(accent, Colors.White, 0.60);
            dict["PrimaryHoverRim"] = MakeFrozenBrush(Color.FromArgb(0xB3, hoverRimColor.R, hoverRimColor.G, hoverRimColor.B));
            dict["PrimaryFocusBorder"] = MakeFrozenBrush(BlendColor(accent, Colors.White, 0.55));
            dict["AccentInk"] = MakeFrozenBrush(RelativeLuminance(accent) > 0.62 ? Color.FromRgb(0x14, 0x14, 0x16) : Colors.White);
            dict["Selection"] = MakeFrozenBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
            dict["WavePlayedBrush"] = MakeFrozenBrush(Color.FromArgb(50, accent.R, accent.G, accent.B));

            if (!explicitColors.ContainsKey("WaveSignalBrush"))
            {
                Color waveColor = isDark ? BlendColor(accent, Colors.White, 0.25) : accent;
                dict["WaveSignalBrush"] = MakeFrozenBrush(Color.FromRgb(waveColor.R, waveColor.G, waveColor.B));
            }

            Color glowPeak = BlendColor(accent, Colors.White, explicitColors.ContainsKey("AccentHover") ? 0.0 : 0.28);
            if (explicitColors.TryGetValue("AccentHover", out Color glowHover))
                glowPeak = glowHover;

            var progressGlow = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0),
                    new GradientStop(Color.FromRgb(glowPeak.R, glowPeak.G, glowPeak.B), 0.5),
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1)
                ]
            };
            progressGlow.Freeze();
            dict["ProgressGlowBrush"] = progressGlow;
        }
        else if (explicitColors.TryGetValue("AccentHover", out Color accentHover))
        {
            dict["PrimaryGlassHoverFill"] = MakeFrozenBrush(accentHover);
        }

        if (explicitColors.TryGetValue("Error", out Color error))
        {
            dict["DestructiveInk"] = MakeFrozenBrush(isDark ? BlendColor(error, Colors.White, 0.22) : BlendColor(error, Colors.Black, 0.14));
            dict["DestructiveGlassFill"] = MakeFrozenBrush(Color.FromArgb(0x38, error.R, error.G, error.B));
            dict["DestructiveGlassHoverFill"] = MakeFrozenBrush(Color.FromArgb(0x54, error.R, error.G, error.B));
            dict["DestructiveGlassRim"] = MakeFrozenBrush(Color.FromArgb(0x80, error.R, error.G, error.B));
            dict["DestructiveHoverRim"] = MakeFrozenBrush(Color.FromArgb(0x99, error.R, error.G, error.B));
            dict["DestructiveFocusBorder"] = MakeFrozenBrush(Color.FromRgb(error.R, error.G, error.B));
        }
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

    private static Color BlendColorPreserveAlpha(Color a, Color b, double amount)
    {
        Color rgb = BlendColor(a, b, amount);
        return Color.FromArgb(a.A, rgb.R, rgb.G, rgb.B);
    }

    private static double RelativeLuminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
}
