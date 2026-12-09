using LuminosaGraphNodeInspector.Scan;
using LuminosaGraphNodeInspector.Settings;

namespace LuminosaGraphNodeInspector.Tests;

public class ScanCacheTests
{
    [Fact]
    public void KeyIsStableAndChangesWithSource()
    {
        var layer = new LayerPlan
        {
            Name = "Project",
            Files =
            {
                new ScanFile { Path = "a.lua", Module = "Project.a", Source = "local x = 1" },
            },
        };

        var first = ScanCache.Key("node.lua", "Lumi.Basic.node", "root", new[] { layer });
        var second = ScanCache.Key("node.lua", "Lumi.Basic.node", "root", new[] { layer });
        Assert.Equal(first, second);

        layer.Files[0].Source = "local x = 2";
        var changed = ScanCache.Key("node.lua", "Lumi.Basic.node", "root", new[] { layer });
        Assert.NotEqual(first, changed);
    }
}
