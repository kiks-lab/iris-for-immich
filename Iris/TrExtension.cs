using Microsoft.UI.Xaml.Markup;

namespace Iris;

/// Un texte d'écran dans les deux langues : Text="{local:Tr Fr='Annuler', En='Cancel'}". Un texte avec une apostrophe : Fr=&quot;…&quot;.
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class TrExtension : MarkupExtension
{
    public string Fr { get; set; } = "";
    public string En { get; set; } = "";
    protected override object ProvideValue() => Tr(Fr, En);
}
