using System.Globalization;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.TrayApp.Actions;
using Xunit;

namespace BCUKCompanion.TrayApp.Tests.Actions;

public sealed class MappingLabelConverterTests
{
    [SkippableFact]
    public void ConvertsAMappingToItsLabel_AndOnlyInThatDirection()
    {
        WindowsOnly.Skip();
        WpfTest.Run(() =>
        {
            var converter = new MappingLabelConverter(mapping => mapping.RewardTitle);
            var culture = CultureInfo.InvariantCulture;

            Assert.Equal("Hydrate", converter.Convert(new EventActionMapping("Hydrate", []), typeof(string), null!, culture));
            Assert.Equal(string.Empty, converter.Convert("not a mapping", typeof(string), null!, culture));
            Assert.Throws<NotSupportedException>(() => converter.ConvertBack("Hydrate", typeof(EventActionMapping), null!, culture));
        });
    }
}
