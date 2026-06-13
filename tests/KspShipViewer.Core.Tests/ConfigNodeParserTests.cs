using KspShipViewer.Core.Config;

namespace KspShipViewer.Core.Tests
{
    public class ConfigNodeParserTests
    {
        [Fact]
        public void Parses_TopLevel_Values()
        {
            const string text = "pid = abc\nname = Test\ntype = Probe\n";

            var root = ConfigNodeParser.Parse(text);

            Assert.Equal("abc", root.GetValue("pid"));
            Assert.Equal("Test", root.GetValue("name"));
            Assert.Equal("Probe", root.GetValue("type"));
        }

        [Fact]
        public void Parses_Nested_Nodes()
        {
            const string text = "ORBIT\n{\n\tSMA = 123\n\tREF = 1\n}\n";

            var root = ConfigNodeParser.Parse(text);
            var orbit = root.GetNode("ORBIT");

            Assert.NotNull(orbit);
            Assert.Equal("123", orbit!.GetValue("SMA"));
            Assert.Equal("1", orbit.GetValue("REF"));
        }

        [Fact]
        public void Preserves_Duplicate_Keys()
        {
            const string text = "PART\n{\n\tattN = top, 1\n\tattN = bottom, 10\n\tsym = 3\n\tsym = 4\n}\n";

            var root = ConfigNodeParser.Parse(text);
            var part = root.GetNode("PART");

            Assert.NotNull(part);
            Assert.Equal(new[] { "top, 1", "bottom, 10" }, part!.GetValues("attN"));
            Assert.Equal(new[] { "3", "4" }, part.GetValues("sym"));
        }

        [Fact]
        public void Preserves_Duplicate_Node_Names()
        {
            const string text = "PART\n{\n}\nPART\n{\n}\nPART\n{\n}\n";

            var root = ConfigNodeParser.Parse(text);

            Assert.Equal(3, System.Linq.Enumerable.Count(root.GetNodes("PART")));
        }

        [Fact]
        public void Splits_Value_On_First_Equals_Only()
        {
            const string text = "0 = Flight,Kerbin\n";

            var root = ConfigNodeParser.Parse(text);

            Assert.Equal("Flight,Kerbin", root.GetValue("0"));
        }

        [Fact]
        public void Handles_Inline_Open_Brace()
        {
            const string text = "MODULE {\n\tname = ModuleCommand\n}\n";

            var root = ConfigNodeParser.Parse(text);
            var module = root.GetNode("MODULE");

            Assert.NotNull(module);
            Assert.Equal("ModuleCommand", module!.GetValue("name"));
        }
    }
}
