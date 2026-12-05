using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace WeatherAnalyser;

[MarkupExtensionReturnType(typeof(string))]
public sealed class UiText(string id) : MarkupExtension
{
    private static readonly ResourceManager Resources = new("WeatherAnalyser.Presentation.UiStrings", typeof(UiText).Assembly);

    public override object ProvideValue(IServiceProvider serviceProvider) => Get(id);

    internal static string Get(string id) =>
        Resources.GetString(id, CultureInfo.CurrentUICulture) ?? throw new MissingManifestResourceException(id);

    internal static string Format(string id, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, Get(id), values);
}
