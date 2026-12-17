using System.Collections;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace PictureViewWidget;

internal static class UiText
{
    public const string DefaultLanguage = "zh-Hans";
    public static IReadOnlyList<(string Language, string Name)> Languages { get; } =
        [(DefaultLanguage, "简体中文"), ("en", "English"), ("ja", "日本語"), ("zh-Hant", "繁體中文")];

    private static readonly ResourceManager Resources = new("PictureViewWidget.Strings", typeof(UiText).Assembly);

    public static string Normalize(string? language) => Languages.Any(option => option.Language == language)
        ? language! : DefaultLanguage;

    public static CultureInfo Culture(string language) => CultureInfo.GetCultureInfo(Normalize(language));

    public static string ScalePercent(double scale)
    {
        var percent = scale * 100;
        return percent.ToString(percent < 1 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";
    }

    public static string Get(string language, string key, params object[] args)
    {
        var culture = Culture(language);
        var text = Resources.GetString(key, culture) ?? throw new MissingManifestResourceException(key);
        return args.Length == 0 ? text : string.Format(culture, text, args);
    }

    public static ResourceDictionary CreateResources(string language)
    {
        var dictionary = new ResourceDictionary();
        foreach (DictionaryEntry entry in Resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!)
        {
            var key = (string)entry.Key;
            dictionary[key] = Get(language, key);
        }
        dictionary["UiLanguage"] = XmlLanguage.GetLanguage(language);
        dictionary["UiFont"] = new FontFamily(language switch
        {
            "ja" => "Segoe UI, Yu Gothic UI",
            "zh-Hant" => "Segoe UI, Microsoft JhengHei UI",
            _ => "Segoe UI, Microsoft YaHei UI"
        });
        return dictionary;
    }
}
