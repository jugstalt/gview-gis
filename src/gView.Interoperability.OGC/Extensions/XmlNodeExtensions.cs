#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace gView.Interoperability.OGC.Extensions;

internal static class XmlNodeExtensions
{
    /// <summary>The trimmed attribute value, null if missing or empty</summary>
    public static string? Attribute(this XmlNode node, string name)
        => node.Attributes?[name]?.Value.NullIfEmpty();

    /// <summary>The child elements with this local name (any namespace)</summary>
    public static IEnumerable<XmlNode> Children(this XmlNode node, string localName)
        => node.ChildNodes.Cast<XmlNode>().Where(n => n.NodeType == XmlNodeType.Element && n.LocalName == localName);

    /// <summary>All child elements</summary>
    public static IEnumerable<XmlElement> Elements(this XmlNode node)
        => node.ChildNodes.OfType<XmlElement>();
}
