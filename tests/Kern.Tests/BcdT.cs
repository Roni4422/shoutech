using System;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests
{
    /// <summary>Barcode designer roll sizes are millimetres, never
    /// screen pixels. Presets cover the common adhesive rolls,
    /// custom sizes round-trip through the saved design, and a
    /// design saved before the millimetre fields existed keeps its
    /// physical size instead of being silently resized.</summary>
    public class BcdT
    {
        [Fact]
        public void RollPresets_IncludeOwnerExamplesInMillimetres()
        {
            Assert.Contains(LabelDesign.RollPresets,
                p => p.WidthMm == 25 && p.HeightMm == 38);
            Assert.Contains(LabelDesign.RollPresets,
                p => p.WidthMm == 38 && p.HeightMm == 50);
        }

        [Fact]
        public void CustomRollSize_RoundTripsThroughDesignJson()
        {
            var design = new LabelDesign
            {
                Name = "Custom roll",
                WidthMm = 33.5,
                HeightMm = 47.25
            };

            var loaded = LabelDesign.FromJson(design.ToJson());

            Assert.NotNull(loaded);
            Assert.Equal(33.5, loaded!.WidthMm);
            Assert.Equal(47.25, loaded.HeightMm);
            Assert.Equal(PageSetup.MmToDip(33.5), loaded.Width, 6);
            Assert.Equal(PageSetup.MmToDip(47.25), loaded.Height, 6);
            Assert.Equal(33.5, loaded.ToStyle().WidthMm);
            Assert.Equal(47.25, loaded.ToStyle().HeightMm);
        }

        [Fact]
        public void LegacyDesign_RecoversMillimetresFromScreenUnits()
        {
            // Payload saved before WidthMm/HeightMm existed: only the
            // legacy device-independent size is present.
            var loaded = LabelDesign.FromJson(
                "{\"Version\":1,\"Name\":\"Legacy\",\"Width\":240,\"Height\":150}");

            Assert.NotNull(loaded);
            Assert.Equal(PageSetup.DipToMm(240), loaded!.WidthMm, 6);
            Assert.Equal(PageSetup.DipToMm(150), loaded.HeightMm, 6);
        }

        [Fact]
        public void RollSize_IsClampedToPhysicalRange()
        {
            var design = new LabelDesign { WidthMm = 500, HeightMm = 1 }
                .Normalized();

            Assert.Equal(200, design.WidthMm);
            Assert.Equal(10, design.HeightMm);
        }
    }
}
