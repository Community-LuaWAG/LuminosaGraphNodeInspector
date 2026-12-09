using System.Text.Json;
using LuminosaGraphNodeInspector.Model;

namespace LuminosaGraphNodeInspector.Tests;

public class GraphDocumentTests
{
    [Fact]
    public void ParsesNodesEdgesSourcesAndStatus()
    {
        const string json = """
        {
          "ok": false,
          "duplicates": ["same"],
          "warnings": [{ "file": "warn.lua", "error": "runtime missing" }],
          "nodes": [
            {
              "id": "start",
              "kind": "entry",
              "cluster": "A",
              "entry": true,
              "source": { "file": "nodes.lua", "line": 12 },
              "edges": [{ "to": "same" }, { "dynamic": true }]
            },
            {
              "id": "same",
              "kind": "stage",
              "cluster": "B",
              "source": { "file": "nodes.lua", "line": 20 },
              "edges": [{ "to": "missing" }]
            },
            {
              "id": "same",
              "kind": "stage",
              "cluster": "B",
              "source": { "file": "nodes.lua", "line": 30 },
              "edges": []
            }
          ]
        }
        """;

        using var jsonDoc = JsonDocument.Parse(json);
        var graph = GraphDocument.FromJson(jsonDoc.RootElement, "root", "node.lua", "Lumi.Basic.node");

        Assert.False(graph.GraphOk);
        Assert.True(graph.Partial);
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Single(graph.Warnings);
        Assert.Single(graph.Duplicates);

        var start = graph.Nodes[0];
        Assert.True(start.Entry);
        Assert.True(start.Source.IsKnown);
        Assert.Equal("nodes.lua", start.Source.File);
        Assert.Equal(12, start.Source.Line);
        Assert.True(start.HasDynamicEdge);

        var same = graph.Nodes[1];
        Assert.True(same.Duplicate);
        Assert.True(same.HasMissingTarget);
        Assert.Equal("missing", same.Edges[0].ToId);
    }

    [Fact]
    public void EmptyNodeListIsNotAnErrorByItself()
    {
        using var jsonDoc = JsonDocument.Parse("""{"ok":true,"nodes":[],"warnings":[],"duplicates":[]}""");
        var graph = GraphDocument.FromJson(jsonDoc.RootElement, "root", "node.lua", "Lumi.Basic.node");

        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Warnings);
        Assert.Empty(graph.Duplicates);
    }

    [Fact]
    public void DynamicEdgeHasNoStaticTarget()
    {
        using var jsonDoc = JsonDocument.Parse("""
        {
          "ok": true,
          "nodes": [
            { "id": "gate", "edges": [{ "dynamic": true }] }
          ]
        }
        """);
        var graph = GraphDocument.FromJson(jsonDoc.RootElement, "root", "node.lua", "Lumi.Basic.node");
        var edge = graph.Nodes.Single().Edges.Single();

        Assert.True(edge.Dynamic);
        Assert.Null(edge.ToId);
        Assert.False(edge.MissingTarget);
    }
}
