using System.IO;
using System.Text.Json;
using LuminosaGraphNodeInspector.Lua;
using LuminosaGraphNodeInspector.Model;
using LuminosaGraphNodeInspector.Scan;

namespace LuminosaGraphNodeInspector.Tests;

public class ScanIntegrationTests
{
    private static string FixtureLuminosa =>
        Path.Combine(AppContext.BaseDirectory, "fixture", "Luminosa");

    [Fact]
    public void RealContractLayoutResolvesToExpectedModule()
    {
        var node = Path.Combine(FixtureLuminosa, "Lumi", "Basic", "node.lua");

        Assert.True(ProjectScan.TryResolveNode(node, out var root, out var module));
        Assert.Equal(Path.GetFullPath(FixtureLuminosa), Path.GetFullPath(root));
        Assert.Equal("Lumi.Basic.node", module);
    }

    [Fact]
    public void FixtureScanProducesGraphSourcesAndWarnings()
    {
        var root = FixtureLuminosa;
        var node = Path.Combine(root, "Lumi", "Basic", "node.lua");
        var layers = ProjectScan.Build(root, "Lumi.Basic.node", null, node);

        var result = Bootstrap.Run(node, "Lumi.Basic.node", root, layers);
        Assert.True(result.Ok, result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.RawJson));

        using var jsonDoc = JsonDocument.Parse(result.RawJson);
        var graph = GraphDocument.FromJson(jsonDoc.RootElement, root, node, "Lumi.Basic.node");

        Assert.Equal(5, graph.Nodes.Count);
        Assert.Single(graph.Warnings);
        Assert.Contains(graph.Nodes, n => n.Id == "stage_1" && n.Duplicate);
        Assert.Contains(graph.Nodes, n => n.HasMissingTarget);
        Assert.Contains(graph.Nodes, n => n.Source != null && n.Source.IsKnown);

        var json = jsonDoc.RootElement;
        Assert.True(json.TryGetProperty("timings", out var timings));
        Assert.True(timings.TryGetProperty("total_ms", out _));
    }

    [Fact]
    public void ScanPlanUsesProjectLayerForFixture()
    {
        var root = FixtureLuminosa;
        var node = Path.Combine(root, "Lumi", "Basic", "node.lua");
        var layers = ProjectScan.Build(root, "Lumi.Basic.node", null, node);

        var project = Assert.Single(layers, l => l.Name == "Project");
        Assert.True(project.Present);
        Assert.Contains(project.Files, f => f.Path.EndsWith("nodes_b.lua", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(project.Modules, m => m.Module == "Project.nodes_b");
    }
}
