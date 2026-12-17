using System.Collections;
using System.Globalization;
using System.Resources;

namespace PictureViewWidget.Tests;

public sealed class UiTextTests
{
    [Theory]
    [InlineData("zh-Hans", "右键选择文件夹")]
    [InlineData("en", "Right-click to select a folder")]
    [InlineData("ja", "右クリックでフォルダーを選択")]
    [InlineData("zh-Hant", "按右鍵選擇資料夾")]
    public void EveryLanguageProvidesTheFullStringSet(string language, string prompt)
    {
        var resources = new ResourceManager("PictureViewWidget.Strings", typeof(UiText).Assembly);
        var baseline = resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var culture = language == UiText.DefaultLanguage ? CultureInfo.InvariantCulture : UiText.Culture(language);
        var localized = resources.GetResourceSet(culture, true, false);
        Assert.NotNull(localized);
        Assert.Equal(Keys(baseline), Keys(localized));
        Assert.All(localized.Cast<DictionaryEntry>(), entry => Assert.False(string.IsNullOrWhiteSpace((string?)entry.Value)));
        Assert.Equal(prompt, UiText.Get(language, "EmptyPrompt"));
        Assert.Contains("sample.webp", UiText.Get(language, "ExcludeFile", "sample.webp"));
        Assert.Contains("10", UiText.Get(language, "FileCount", 10));
    }

    [Fact]
    public void MissingOrUnknownLanguageUsesSimplifiedChinese()
    {
        Assert.Equal(UiText.DefaultLanguage, UiText.Normalize(null));
        Assert.Equal("右键选择文件夹", UiText.Get("fr", "EmptyPrompt"));
    }

    private static string[] Keys(ResourceSet source) => source.Cast<DictionaryEntry>()
        .Select(entry => (string)entry.Key).Order(StringComparer.Ordinal).ToArray();
}
