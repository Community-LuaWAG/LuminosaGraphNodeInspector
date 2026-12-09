using System.IO;
using System.Windows;
using LuminosaGraphNodeInspector.Settings;

namespace LuminosaGraphNodeInspector.Tests;

public class LayoutStoreTests
{
    [Fact]
    public void SaveAndLoadRoundTripsPoints()
    {
        var fakeNode = Path.Combine(Path.GetTempPath(), "lgn-layout-" + Guid.NewGuid() + ".node.lua");
        var file = LayoutStore.PathForTests(fakeNode);
        try
        {
            LayoutStore.Save(fakeNode, new Dictionary<string, Point>
            {
                ["a|1"] = new Point(12.5, -7.25),
                ["b|2"] = new Point(0, 99),
            });

            var loaded = LayoutStore.Load(fakeNode);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(12.5, loaded["a|1"].X);
            Assert.Equal(-7.25, loaded["a|1"].Y);
            Assert.Equal(99, loaded["b|2"].Y);
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void MissingFileLoadsEmpty()
    {
        var fakeNode = Path.Combine(Path.GetTempPath(), "lgn-missing-" + Guid.NewGuid() + ".node.lua");
        Assert.Empty(LayoutStore.Load(fakeNode));
    }
}
