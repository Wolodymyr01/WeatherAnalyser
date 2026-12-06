using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;

namespace WeatherAnalyser;

public sealed record LanguageOption(string Code, string NativeName, string ShortCode);

public sealed class Localizer : INotifyPropertyChanged
{
    public static readonly LanguageOption[] SupportedLanguages =
    [
        new("en", "English", "EN"),
        new("es", "Español", "ES"),
        new("fr", "Français", "FR"),
        new("de", "Deutsch", "DE"),
        new("pl", "Polski", "PL"),
        new("uk", "Українська", "UK"),
        new("be", "Беларуская", "BE")
    ];

    public static Localizer Instance { get; } = new();
    private static readonly ResourceManager Resources = new("WeatherAnalyser.Presentation.UiStrings", typeof(UiText).Assembly);

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    public string CurrentCode { get; private set; } = "en";

    public string this[string key] => Get(key);

    public void SetLanguage(string? code)
    {
        var normalized = SupportedLanguages.Any(lang => lang.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
            ? code!.ToLowerInvariant()
            : "en";
        var culture = normalized == "en" ? CultureInfo.GetCultureInfo("en-GB") : CultureInfo.GetCultureInfo(normalized);
        CurrentCode = normalized;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        LanguageChanged?.Invoke();
    }

    internal static string Get(string id) =>
        Resources.GetString(id, CultureInfo.CurrentUICulture)
        ?? Resources.GetString(id, CultureInfo.InvariantCulture)
        ?? id;

    internal static string Format(string id, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, Get(id), values);
}

[MarkupExtensionReturnType(typeof(object))]
public sealed class UiText(string id) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{id}]")
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay
        };
        return binding.ProvideValue(serviceProvider);
    }

    internal static string Get(string id) => Localizer.Get(id);

    internal static string Format(string id, params object?[] values) => Localizer.Format(id, values);
}
