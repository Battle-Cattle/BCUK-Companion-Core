using System.Globalization;
using System.Windows.Data;
using BCUKCompanion.Core.Actions;

namespace BCUKCompanion.TrayApp.Actions;

/// <summary>Turns a mapping into its row text in the mappings list, which can depend on the other mappings.</summary>
/// <param name="labelFor">Works out a mapping's row text.</param>
internal sealed class MappingLabelConverter(Func<EventActionMapping, string> labelFor) : IValueConverter
{
    /// <inheritdoc/>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is EventActionMapping mapping ? labelFor(mapping) : string.Empty;

    /// <inheritdoc/>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException("The mappings list is read-only.");
}
