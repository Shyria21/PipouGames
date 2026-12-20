using System.Text;

namespace PipouGames.Core;

/// <summary>Nœud des fichiers de configuration de Steam (texte ou binaire).</summary>
public sealed class VdfNode
{
    public string? Value;
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? this[string key] => Children.GetValueOrDefault(key);

    public VdfNode? Path(params string[] keys)
    {
        var node = this;
        foreach (var k in keys)
        {
            node = node[k];
            if (node is null) return null;
        }
        return node;
    }

    public string? Text(params string[] keys) => Path(keys)?.Value;
}

public static class Vdf
{
    public static VdfNode ParseText(string text)
    {
        var pos = 0;
        return ParseBlock(text, ref pos);
    }

    static VdfNode ParseBlock(string s, ref int pos)
    {
        var node = new VdfNode();
        while (true)
        {
            var key = Token(s, ref pos);
            if (key is null || key is { Quoted: false, Text: "}" }) return node;
            var next = Token(s, ref pos);
            if (next is null) return node;
            node.Children[key.Text] = next is { Quoted: false, Text: "{" }
                ? ParseBlock(s, ref pos)
                : new VdfNode { Value = next.Text };
        }
    }

    sealed record Tok(string Text, bool Quoted);

    static Tok? Token(string s, ref int pos)
    {
        while (pos < s.Length)
        {
            if (char.IsWhiteSpace(s[pos])) pos++;
            else if (s[pos] == '/' && pos + 1 < s.Length && s[pos + 1] == '/') while (pos < s.Length && s[pos] != '\n') pos++;
            else break;
        }
        if (pos >= s.Length) return null;
        if (s[pos] is '{' or '}') return new Tok(s[pos++].ToString(), false);

        var sb = new StringBuilder();
        if (s[pos] == '"')
        {
            pos++;
            while (pos < s.Length && s[pos] != '"')
            {
                if (s[pos] == '\\' && pos + 1 < s.Length)
                {
                    pos++;
                    sb.Append(s[pos] switch { 'n' => '\n', 't' => '\t', var c => c });
                }
                else sb.Append(s[pos]);
                pos++;
            }
            pos++;
            return new Tok(sb.ToString(), true);
        }
        while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] is not ('{' or '}' or '"')) sb.Append(s[pos++]);
        return new Tok(sb.ToString(), true);
    }

    /// <summary>Lit un bloc binaire. Avec une table, les clés sont des numéros ; sans table, elles sont écrites en toutes lettres.</summary>
    public static VdfNode ParseBinary(byte[] b, ref int p, IReadOnlyList<string>? table)
    {
        var node = new VdfNode();
        while (true)
        {
            var type = b[p++];
            if (type == 8) return node;
            string key;
            if (table is null) key = CString(b, ref p);
            else
            {
                key = table[BitConverter.ToInt32(b, p)];
                p += 4;
            }
            switch (type)
            {
                case 0: node.Children[key] = ParseBinary(b, ref p, table); break;
                case 1: node.Children[key] = new VdfNode { Value = CString(b, ref p) }; break;
                case 2 or 3 or 4 or 6: node.Children[key] = new VdfNode { Value = BitConverter.ToInt32(b, p).ToString() }; p += 4; break;
                case 7 or 10: node.Children[key] = new VdfNode { Value = BitConverter.ToInt64(b, p).ToString() }; p += 8; break;
                default: throw new InvalidDataException($"Type inconnu {type}");
            }
        }
    }

    public static string CString(byte[] b, ref int p)
    {
        var end = Array.IndexOf(b, (byte)0, p);
        if (end < 0) throw new InvalidDataException("Texte non terminé");
        var s = Encoding.UTF8.GetString(b, p, end - p);
        p = end + 1;
        return s;
    }
}
