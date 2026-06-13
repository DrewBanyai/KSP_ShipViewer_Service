using System;
using System.IO;
using System.Linq;
using KspShipViewer.Core.Config;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Core.Tests
{
    public class RenderJobBuilderTests
    {
        private static string FixturePath =>
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample-vessel.txt");

        private static RenderJob BuildFromFixture()
        {
            var text = File.ReadAllText(FixturePath);
            var root = ConfigNodeParser.Parse(text);
            return RenderJobBuilder.Build(root);
        }

        [Fact]
        public void Reads_Vessel_Header()
        {
            var job = BuildFromFixture();

            Assert.Equal("33102416d4904567b8bc7c0fd66469c4", job.VesselId);
            Assert.Equal("The Fuckening V5", job.VesselName);
            Assert.Equal("Probe", job.VesselType);
        }

        [Fact]
        public void Flattens_All_Parts()
        {
            var job = BuildFromFixture();

            // The sample craft contains 15 PART nodes.
            Assert.Equal(15, job.Parts.Count);
        }

        [Fact]
        public void Resolves_Root_Part()
        {
            var job = BuildFromFixture();
            var root = job.Parts[0];

            Assert.Equal("probeStackLarge", root.Name);
            Assert.Equal(0, root.Parent);
            Assert.Equal(1, root.Rotation.W);
        }

        [Fact]
        public void Preserves_Dotted_Part_Name()
        {
            var job = BuildFromFixture();

            // KSP save files write the part id with underscores replaced by dots
            // (cfg "Decoupler_0" -> save "Decoupler.0"). The dotted id is the real
            // lookup key and must NOT be truncated.
            Assert.Contains(job.Parts, p => p.Name == "Decoupler.0");
        }

        [Fact]
        public void Captures_Variant_Name()
        {
            var job = BuildFromFixture();

            // The decoupler declares moduleVariantName = Metallic.
            Assert.Contains(job.Parts, p => p.VariantName == "Metallic");
            // The struts declare moduleVariantName = Gray.
            Assert.Contains(job.Parts, p => p.VariantName == "Gray");
        }

        [Fact]
        public void Parses_Part_Transform()
        {
            var job = BuildFromFixture();
            var solarPanel = job.Parts.First(p => p.Name == "solarPanels5");

            // Solar panels sit slightly above the root and are offset radially.
            Assert.NotEqual(0, solarPanel.Position.Y);
            Assert.Equal(1, Math.Abs(solarPanel.MirrorScale.X));
        }
    }
}
