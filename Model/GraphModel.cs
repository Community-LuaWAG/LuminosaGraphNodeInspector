using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LuminosaGraphNodeInspector.Model;

public sealed class SourceLocation
{
    public string File;
    public int Line;

    public bool IsKnown => !string.IsNullOrWhiteSpace(File) && Line > 0;
}

public sealed class EdgeRecord
{
    public string FromId;
    public string ToId;
    public bool Dynamic;
    public bool MissingTarget;
}

public sealed class NodeRecord
{
    public string Id;
    public string Kind;
    public string Cluster;
    public bool Entry;
    public bool Terminal;
    public bool Duplicate;
    public SourceLocation Source;
    public readonly List<EdgeRecord> Edges = new();

    public bool HasDynamicEdge
    {
        get
        {
            foreach (var edge in Edges)
            {
                if (edge.Dynamic) return true;
            }
            return false;
        }
    }

    public bool HasMissingTarget
    {
        get
        {
            foreach (var edge in Edges)
            {
                if (edge.MissingTarget) return true;
            }
            return false;
        }
    }

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Kind)) parts.Add(Kind);
            if (!string.IsNullOrWhiteSpace(Cluster)) parts.Add(Cluster);
            return string.Join(" · ", parts);
        }
    }
}

public sealed class GraphDocument
{
    public string ProjectRoot;
    public string NodeModulePath;
    public string NodeModuleName;
    public bool GraphOk;
    public bool Partial;
    public string ScopeError;
    public readonly List<NodeRecord> Nodes = new();
    public readonly List<string> Duplicates = new();
    public readonly List<string> Failures = new();
    public readonly List<string> Warnings = new();

    public static GraphDocument FromJson(JsonElement root, string projectRoot, string nodeModulePath,
                                         string nodeModuleName)
    {
        var document = new GraphDocument
        {
            ProjectRoot = projectRoot,
            NodeModulePath = nodeModulePath,
            NodeModuleName = nodeModuleName,
            GraphOk = root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
            ScopeError = root.TryGetProperty("scope_error", out var scope) &&
                         scope.ValueKind == JsonValueKind.String
                ? scope.GetString()
                : null,
        };

        if (root.TryGetProperty("duplicates", out var duplicates) &&
            duplicates.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in duplicates.EnumerateArray())
            {
                if (d.ValueKind == JsonValueKind.String)
                {
                    document.Duplicates.Add(d.GetString());
                }
                else if (d.ValueKind == JsonValueKind.Object &&
                         d.TryGetProperty("id", out var id) &&
                         id.ValueKind == JsonValueKind.String)
                {
                    document.Duplicates.Add(id.GetString());
                }
            }
        }

        var byId = new Dictionary<string, NodeRecord>(StringComparer.Ordinal);
        if (root.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nodes.EnumerateArray())
            {
                if (n.ValueKind != JsonValueKind.Object) continue;

                var node = new NodeRecord
                {
                    Id = ReadString(n, "id") ?? "(no id)",
                    Kind = ReadString(n, "kind"),
                    Cluster = ReadString(n, "cluster"),
                    Entry = ReadBool(n, "entry"),
                    Terminal = ReadBool(n, "terminal"),
                };

                if (n.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
                {
                    node.Source = new SourceLocation
                    {
                        File = ReadString(source, "file"),
                        Line = ReadInt(source, "line"),
                    };
                }

                if (n.TryGetProperty("edges", out var edges) && edges.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in edges.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        var edge = new EdgeRecord
                        {
                            FromId = node.Id,
                            ToId = ReadString(e, "to"),
                            Dynamic = ReadBool(e, "dynamic"),
                        };
                        node.Edges.Add(edge);
                    }
                }

                node.Duplicate = document.Duplicates.Contains(node.Id);
                document.Nodes.Add(node);

                if (!byId.ContainsKey(node.Id))
                {
                    byId[node.Id] = node;
                }
            }
        }

        foreach (var node in document.Nodes)
        {
            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic) continue;
                if (edge.ToId == null || !byId.ContainsKey(edge.ToId))
                {
                    edge.MissingTarget = true;
                }
            }
        }

        if (root.TryGetProperty("warnings", out var warnings) &&
            warnings.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in warnings.EnumerateArray())
            {
                if (w.ValueKind != JsonValueKind.Object) continue;
                var file = ReadString(w, "file") ?? "?";
                var error = ReadString(w, "error") ?? "";
                document.Warnings.Add(Path.GetFileName(file) + "：" + error);
            }
        }

        document.Partial = document.Warnings.Count > 0 ||
                           (!document.GraphOk &&
                            (document.Failures.Count > 0 || document.Duplicates.Count > 0 ||
                             document.ScopeError != null));
        return document;
    }

    private static string ReadString(JsonElement e, string name)
    {
        return e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;
    }

    private static bool ReadBool(JsonElement e, string name)
    {
        return e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
    }

    private static int ReadInt(JsonElement e, string name)
    {
        return e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number &&
               p.TryGetInt32(out var n)
            ? n
            : 0;
    }
}

