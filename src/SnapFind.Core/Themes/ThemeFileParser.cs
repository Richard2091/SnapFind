using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnapFind.Core.Themes;

public enum ThemeCornerStyle
{
    None = 0,
    Small = 1,
    Round = 2
}

/// <summary>Optional <c>metrics</c> block of a user theme.</summary>
public sealed record ThemeMetrics(
    ThemeCornerStyle? CornerStyle,
    double? FallbackCornerRadius,
    double? ItemCornerRadius,
    double? ItemHeight,
    string? FontFamily,
    double? SpecularOpacity);

/// <summary>Outcome of <see cref="ThemeFileParser.Parse"/>: either a theme or at least one Chinese error message.</summary>
public sealed record ThemeParseResult(ThemeDefinition? Theme, IReadOnlyList<string> Errors)
{
    public bool Success => Theme is not null;

    public string ErrorSummary => string.Join("；", Errors);
}

/// <summary>
/// Parses and validates <c>themes/&lt;theme-id&gt;/theme.json</c> (docs/ui-and-extensibility.md §2) in isolation:
/// JSON syntax, root fields, required palette tokens and color formats. Nothing is applied here; the caller swaps
/// live resources only after a successful parse (and after the brush dictionary has been built).
/// </summary>
/// <remarks>
/// Each palette (<c>light</c> / <c>dark</c>) starts from the matching palette of the <c>base</c> built-in theme.
/// Core tokens also re-derive their dependent colors (e.g. <c>accent</c> tints selection and badges), and the
/// optional fine-grained tokens are applied last so they always win. An appearance that is not declared is
/// inherited from <c>base</c> unchanged.
/// </remarks>
public static class ThemeFileParser
{
    public const string FileName = "theme.json";
    public const string SchemaFileName = "theme.schema.json";

    /// <summary>Upper bound for a theme file; anything larger is certainly not a hand-written token file.</summary>
    public const int MaxFileBytes = 256 * 1024;

    private const string ColorPattern = "^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 16
    };

    private static readonly JsonSerializerOptions SchemaWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Token(string Key, bool Required, string Description, Func<ThemePaletteSpec, string, ThemePaletteSpec> Apply);

    private static readonly Token[] Tokens =
    [
        // Required core tokens (spec §2.1); listed first so the optional tokens below can override what they derive.
        new("surfaceBg", true, "浮窗主背景（同时作为侧边栏、迷你搜索框与菜单的默认背景）",
            (p, v) => p with { WindowBg = v, SidebarBg = v, MiniBg = v, MenuBg = v }),
        new("surfaceBorder", true, "浮窗描边",
            (p, v) => p with { BorderMid = v, BorderBottomRight = v }),
        new("specularHighlight", true, "玻璃高光：左上角折光亮边与顶部高光条",
            (p, v) => p with { BorderTopLeft = v, SpecularHighlight = v }),
        new("accent", true, "强调色（同时派生选中、徽标与通知的半透明色）",
            (p, v) => p with
            {
                Accent = v,
                AccentSoftBg = WithAlpha(v, 0x1E),
                AccentBorder = WithAlpha(v, 0x48),
                SelectionBrush = WithAlpha(v, 0x44),
                BadgeBg = WithAlpha(v, 0x18),
                BadgeBorder = WithAlpha(v, 0x34),
                ToastBg = WithAlpha(v, 0x24),
                ToastBorder = WithAlpha(v, 0x46)
            }),
        new("itemHoverBg", true, "结果项悬停背景", (p, v) => p with { HoverBg = v }),
        new("itemSelectedBg", true, "结果项选中背景", (p, v) => p with { SelectedBg = v }),
        new("textPrimary", true, "主文字", (p, v) => p with { TextPrimary = v, ToastText = v }),
        new("textSecondary", true, "次要文字", (p, v) => p with { TextSecondary = v }),

        // Optional fine-grained tokens.
        new("textMuted", false, "弱化文字", (p, v) => p with { TextMuted = v }),
        new("sidebarBg", false, "Quick Switch 侧边栏背景", (p, v) => p with { SidebarBg = v }),
        new("miniBg", false, "资源管理器迷你搜索框背景", (p, v) => p with { MiniBg = v }),
        new("menuBg", false, "快捷菜单背景", (p, v) => p with { MenuBg = v }),
        new("accentSoftBg", false, "强调色浅底", (p, v) => p with { AccentSoftBg = v }),
        new("accentBorder", false, "强调色描边", (p, v) => p with { AccentBorder = v }),
        new("selectionBg", false, "输入框文字选区", (p, v) => p with { SelectionBrush = v }),
        new("inputBg", false, "输入框背景", (p, v) => p with { InputBg = v }),
        new("inputBorder", false, "输入框描边", (p, v) => p with { InputBorder = v }),
        new("badgeBg", false, "徽标背景", (p, v) => p with { BadgeBg = v }),
        new("badgeBorder", false, "徽标描边", (p, v) => p with { BadgeBorder = v }),
        new("footerBg", false, "底栏背景", (p, v) => p with { FooterBg = v }),
        new("divider", false, "分隔线", (p, v) => p with { Divider = v }),
        new("scrollThumb", false, "滚动条滑块", (p, v) => p with { ScrollThumb = v }),
        new("scrollThumbHover", false, "滚动条滑块（悬停）", (p, v) => p with { ScrollThumbHover = v }),
        new("warningBg", false, "状态提示条背景", (p, v) => p with { WarningBg = v }),
        new("warningBorder", false, "状态提示条描边", (p, v) => p with { WarningBorder = v }),
        new("warningText", false, "警告文字", (p, v) => p with { WarningText = v }),
        new("toastBg", false, "通知背景", (p, v) => p with { ToastBg = v }),
        new("toastBorder", false, "通知描边", (p, v) => p with { ToastBorder = v }),
        new("toastText", false, "通知文字", (p, v) => p with { ToastText = v }),
        new("iconFallback", false, "无图标时的占位图标色", (p, v) => p with { IconFallback = v }),
    ];

    /// <summary>Token keys every declared <c>light</c> / <c>dark</c> block must contain.</summary>
    public static IReadOnlyList<string> RequiredTokenKeys { get; } = Tokens.Where(t => t.Required).Select(t => t.Key).ToArray();

    /// <summary>Additional token keys a palette block may contain.</summary>
    public static IReadOnlyList<string> OptionalTokenKeys { get; } = Tokens.Where(t => !t.Required).Select(t => t.Key)
        .Append("resultBadges").ToArray();

    /// <summary>
    /// Parses one theme file. <paramref name="themeId"/> is the name of the folder that holds it; a declared
    /// <c>"id"</c> must match it so the ID stored in settings.jsonc always points at a stable location.
    /// </summary>
    public static ThemeParseResult Parse(string json, string themeId, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            return Fail(string.Create(CultureInfo.InvariantCulture, $"第 {(ex.LineNumber ?? 0) + 1} 行附近语法错误：{ex.Message}"));
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail("根节点必须是对象 { ... }");
            }

            var errors = new List<string>();

            if (BuiltInThemes.IsBuiltIn(themeId))
            {
                errors.Add($"主题 ID \"{themeId}\" 与内置主题重名，请重命名主题文件夹");
            }

            string? declaredId = ReadOptionalString(root, "id", errors);
            if (declaredId is not null && !string.Equals(declaredId.Trim(), themeId, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"\"id\" 为 \"{declaredId}\"，必须与所在文件夹名 \"{themeId}\" 一致");
            }

            string? name = ReadOptionalString(root, "name", errors);
            string? description = ReadOptionalString(root, "description", errors);

            ThemeDefinition baseTheme = BuiltInThemes.GetById(null);
            string? baseId = ReadOptionalString(root, "base", errors);
            if (baseId is not null)
            {
                if (BuiltInThemes.TryGetById(baseId) is { } found)
                {
                    baseTheme = found;
                }
                else
                {
                    errors.Add($"\"base\" 为未知的内置主题 \"{baseId}\"，可选：{string.Join(" / ", BuiltInThemes.All.Select(t => t.Id))}");
                }
            }

            ThemeBackdropStyle? backdrop = null;
            string? backdropRaw = ReadOptionalString(root, "backdrop", errors);
            if (backdropRaw is not null)
            {
                if (Enum.TryParse(backdropRaw.Trim(), ignoreCase: true, out ThemeBackdropStyle parsedBackdrop) && Enum.IsDefined(parsedBackdrop))
                {
                    backdrop = parsedBackdrop;
                }
                else
                {
                    errors.Add($"\"backdrop\" 为 \"{backdropRaw}\"，只能是 \"Acrylic\" 或 \"Mica\"");
                }
            }

            bool hasLight = root.TryGetProperty("light", out JsonElement lightEl);
            bool hasDark = root.TryGetProperty("dark", out JsonElement darkEl);
            if (!hasLight && !hasDark)
            {
                errors.Add("至少需要提供 \"light\" 或 \"dark\" 配色");
            }

            ThemePaletteSpec light = hasLight ? ReadPalette(lightEl, "light", baseTheme.Light, errors) : baseTheme.Light;
            ThemePaletteSpec dark = hasDark ? ReadPalette(darkEl, "dark", baseTheme.Dark, errors) : baseTheme.Dark;
            if (backdrop is { } style)
            {
                light = light with { Backdrop = style };
                dark = dark with { Backdrop = style };
            }

            ThemeMetrics? metrics = root.TryGetProperty("metrics", out JsonElement metricsEl)
                ? ReadMetrics(metricsEl, errors)
                : null;

            if (errors.Count > 0)
            {
                return new ThemeParseResult(null, errors);
            }

            var theme = new ThemeDefinition(
                themeId,
                string.IsNullOrWhiteSpace(name) ? themeId : name.Trim(),
                light,
                dark)
            {
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                IsUserDefined = true,
                SourcePath = sourcePath,
                Metrics = metrics
            };

            return new ThemeParseResult(theme, []);
        }
    }

    /// <summary>True for <c>#RGB</c>, <c>#ARGB</c>, <c>#RRGGBB</c> and <c>#AARRGGBB</c>.</summary>
    public static bool IsValidColor(string? value)
    {
        if (value is null || value.Length is not (4 or 5 or 7 or 9) || value[0] != '#')
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>JSON Schema for theme.json, generated from the token table so editor completion never drifts.</summary>
    public static string BuildSchema()
    {
        var tokenProps = new JsonObject();
        foreach (Token token in Tokens)
        {
            tokenProps[token.Key] = new JsonObject
            {
                ["type"] = "string",
                ["pattern"] = ColorPattern,
                ["description"] = (token.Required ? "【必备】" : string.Empty) + token.Description
            };
        }

        var badgeColors = new JsonObject();
        foreach (string component in new[] { "foreground", "background", "border" })
        {
            badgeColors[component] = new JsonObject { ["type"] = "string", ["pattern"] = ColorPattern };
        }

        tokenProps["resultBadges"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "搜索类型标签，支持内置类型、plugin:插件标识、type:插件标识:类型标识",
            ["additionalProperties"] = new JsonObject
            {
                ["type"] = "object", ["properties"] = badgeColors, ["additionalProperties"] = false
            }
        };

        var palette = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray(RequiredTokenKeys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()),
            ["properties"] = tokenProps,
            ["additionalProperties"] = false
        };

        static JsonObject Number(string description, double min, double max) => new()
        {
            ["type"] = "number",
            ["minimum"] = min,
            ["maximum"] = max,
            ["description"] = description
        };

        var root = new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["title"] = "SnapFind theme.json",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["$schema"] = new JsonObject { ["type"] = "string" },
                ["id"] = new JsonObject { ["type"] = "string", ["description"] = "主题 ID，必须与所在文件夹名一致" },
                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "设置页中显示的主题名称" },
                ["description"] = new JsonObject { ["type"] = "string", ["description"] = "设置页中显示的一句话简介" },
                ["base"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(BuiltInThemes.All.Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray()),
                    ["description"] = "继承的内置主题：未声明的 Token 与未声明的深/浅色外观沿用它"
                },
                ["backdrop"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(Enum.GetNames<ThemeBackdropStyle>().Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                    ["description"] = "窗口材质"
                },
                ["light"] = new JsonObject { ["$ref"] = "#/definitions/palette", ["description"] = "浅色外观" },
                ["dark"] = new JsonObject { ["$ref"] = "#/definitions/palette", ["description"] = "深色外观" },
                ["metrics"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "尺寸与字体（已校验，部分界面尚未使用）",
                    ["properties"] = new JsonObject
                    {
                        ["cornerStyle"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("none", "small", "round"),
                            ["description"] = "Win11 DWM 窗口圆角偏好"
                        },
                        ["fallbackCornerRadius"] = Number("非 DWM 软件降级模式下的窗口圆角", 0, 64),
                        ["itemCornerRadius"] = Number("结果项圆角", 0, 64),
                        ["itemHeight"] = Number("结果项高度", 24, 120),
                        ["fontFamily"] = new JsonObject { ["type"] = "string", ["description"] = "字体族，逗号分隔回退链" },
                        ["specularOpacity"] = Number("高光层不透明度", 0, 1)
                    },
                    ["additionalProperties"] = false
                }
            },
            ["anyOf"] = new JsonArray(
                new JsonObject { ["required"] = new JsonArray("light") },
                new JsonObject { ["required"] = new JsonArray("dark") }),
            ["definitions"] = new JsonObject { ["palette"] = palette },
            ["allowTrailingCommas"] = true
        };

        return root.ToJsonString(SchemaWriteOptions) + "\r\n";
    }

    private static ThemePaletteSpec ReadPalette(JsonElement element, string mode, ThemePaletteSpec basePalette, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"\"{mode}\" 必须是对象 {{ ... }}");
            return basePalette;
        }

        string[] missing = Tokens
            .Where(t => t.Required && !element.TryGetProperty(t.Key, out _))
            .Select(t => t.Key)
            .ToArray();
        if (missing.Length > 0)
        {
            errors.Add($"\"{mode}\" 缺少必备 Token：{string.Join("、", missing)}");
        }

        ThemePaletteSpec palette = basePalette;
        foreach (Token token in Tokens)
        {
            if (!element.TryGetProperty(token.Key, out JsonElement value))
            {
                continue;
            }

            string? raw = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
            if (!IsValidColor(raw))
            {
                string shown = value.ValueKind == JsonValueKind.String ? $"\"{value.GetString()}\"" : value.GetRawText();
                errors.Add($"{mode}.{token.Key} 的颜色值 {shown} 无效，应为 #RRGGBB 或 #AARRGGBB");
                continue;
            }

            palette = token.Apply(palette, raw!);
        }

        if (!element.TryGetProperty("resultBadges", out JsonElement badges)) return palette;
        if (badges.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{mode}.resultBadges 必须是对象");
            return palette;
        }

        var colors = new Dictionary<string, ResultBadgeColors>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty badge in badges.EnumerateObject())
        {
            string path = $"{mode}.resultBadges.{badge.Name}";
            if (string.IsNullOrWhiteSpace(badge.Name) || badge.Value.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{path} 必须为有名称的颜色对象");
                continue;
            }

            foreach (JsonProperty component in badge.Value.EnumerateObject())
            {
                if (component.Name is not ("foreground" or "background" or "border")
                    || component.Value.ValueKind != JsonValueKind.String || !IsValidColor(component.Value.GetString()))
                {
                    errors.Add($"{path}.{component.Name} 不是有效的标签颜色");
                }
            }

            string? Read(string key) => badge.Value.TryGetProperty(key, out JsonElement value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            colors[badge.Name] = new(Read("foreground"), Read("background"), Read("border"));
        }

        return palette with { ResultBadges = colors };
    }

    private static ThemeMetrics? ReadMetrics(JsonElement element, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add("\"metrics\" 必须是对象 { ... }");
            return null;
        }

        ThemeCornerStyle? cornerStyle = null;
        if (element.TryGetProperty("cornerStyle", out JsonElement cornerEl))
        {
            if (cornerEl.ValueKind == JsonValueKind.String &&
                Enum.TryParse(cornerEl.GetString(), ignoreCase: true, out ThemeCornerStyle parsed) &&
                Enum.IsDefined(parsed))
            {
                cornerStyle = parsed;
            }
            else
            {
                errors.Add($"metrics.cornerStyle 为 {cornerEl.GetRawText()}，只能是 \"none\"、\"small\" 或 \"round\"");
            }
        }

        string? fontFamily = null;
        if (element.TryGetProperty("fontFamily", out JsonElement fontEl))
        {
            if (fontEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fontEl.GetString()))
            {
                fontFamily = fontEl.GetString()!.Trim();
            }
            else
            {
                errors.Add("metrics.fontFamily 必须是非空字符串");
            }
        }

        return new ThemeMetrics(
            cornerStyle,
            ReadNumber(element, "fallbackCornerRadius", 0, 64, errors),
            ReadNumber(element, "itemCornerRadius", 0, 64, errors),
            ReadNumber(element, "itemHeight", 24, 120, errors),
            fontFamily,
            ReadNumber(element, "specularOpacity", 0, 1, errors));
    }

    private static double? ReadNumber(JsonElement parent, string key, double min, double max, List<string> errors)
    {
        if (!parent.TryGetProperty(key, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double value) && value >= min && value <= max)
        {
            return value;
        }

        errors.Add(string.Create(CultureInfo.InvariantCulture, $"metrics.{key} 必须是 {min}–{max} 之间的数字（当前为 {el.GetRawText()}）"));
        return null;
    }

    private static string? ReadOptionalString(JsonElement root, string key, List<string> errors)
    {
        if (!root.TryGetProperty(key, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }

        errors.Add($"\"{key}\" 必须是字符串");
        return null;
    }

    /// <summary>Re-tints a valid color with <paramref name="alpha"/> (e.g. derive a 12 % accent wash from the accent).</summary>
    internal static string WithAlpha(string color, byte alpha)
    {
        ReadOnlySpan<char> hex = color.AsSpan(1);
        ReadOnlySpan<char> rgb = hex.Length switch
        {
            3 => hex,
            4 => hex[1..],
            6 => hex,
            _ => hex[2..]
        };

        string expanded = rgb.Length == 3
            ? new string([rgb[0], rgb[0], rgb[1], rgb[1], rgb[2], rgb[2]])
            : rgb.ToString();

        return string.Create(CultureInfo.InvariantCulture, $"#{alpha:X2}{expanded.ToUpperInvariant()}");
    }

    private static ThemeParseResult Fail(string error) => new(null, [error]);
}
