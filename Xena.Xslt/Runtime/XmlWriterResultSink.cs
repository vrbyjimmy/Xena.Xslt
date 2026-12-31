// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Passes the principal result to an <see cref="XmlWriter"/> while it is built
/// (the .NET counterpart of phoxtrot's SAX result sink). An exception of the
/// writer stops the transformation at once: it is carried out of the engine as
/// <see cref="HandlerException"/>, which no <c>xsl:try</c> catches.
/// </summary>
internal sealed class XmlWriterResultSink : IResultDrainSink
{
    private readonly XmlWriter writer;
    private int open;

    /// <summary>Create the sink and start the document.</summary>
    internal XmlWriterResultSink(XmlWriter writer)
    {
        this.writer = writer;
    }

    public void WriteNode(IXdmNode node)
    {
        if (node.IsAttribute || node.Kind == XdmNodeKind.Namespace)
            throw new ArgumentException("An attribute or namespace node cannot be written as XML content");
        Guard(() =>
        {
            if (node.IsDocument)
            {
                for (var i = 0; i < node.ChildCount; i++)
                    this.Write(node.GetChildAtIndex(i));
            }
            else
            {
                this.Write(node);
            }
        });
    }

    public void StartElement(IXdmNode element)
    {
        Guard(() => this.Start(element));
        this.open++;
    }

    public void EndElement()
    {
        Guard(this.writer.WriteEndElement);
        this.open--;
    }

    public void Finish()
    {
        Guard(this.writer.Flush);
    }

    public void Flush()
    {
        // The nodes were passed on as they came
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException or IOException)
        {
            throw new HandlerException(ex);
        }
    }

    private void Start(IXdmNode element)
    {
        var name = element.Name!;
        this.writer.WriteStartElement(name.Prefix, name.LocalName, name.NamespaceUri);
        var declarations = this.open == 0 ? (IEnumerable<KeyValuePair<string, string>>)element.GetInScopeNamespaces() : element.DeclaredNamespaces;
        foreach (var (prefix, uri) in declarations)
        {
            if (prefix == "xml" || (prefix == name.Prefix && uri == name.NamespaceUri))
                continue;
            if (prefix.Length == 0)
            {
                if (name.Prefix.Length > 0)
                    this.writer.WriteAttributeString("xmlns", uri);
            }
            else
            {
                this.writer.WriteAttributeString("xmlns", prefix, "http://www.w3.org/2000/xmlns/", uri);
            }
        }
        for (var i = 0; i < element.AttributeCount; i++)
        {
            var attribute = element.GetAttributeAtIndex(i);
            var attributeName = attribute.Name!;
            this.writer.WriteAttributeString(attributeName.Prefix, attributeName.LocalName, attributeName.NamespaceUri, attribute.Value);
        }
    }

    private void Write(IXdmNode node)
    {
        switch (node.Kind)
        {
            case XdmNodeKind.Element:
                this.Start(node);
                this.open++;
                for (var i = 0; i < node.ChildCount; i++)
                    this.Write(node.GetChildAtIndex(i));
                this.writer.WriteEndElement();
                this.open--;
                break;
            case XdmNodeKind.Text:
                this.writer.WriteString(node.Value);
                break;
            case XdmNodeKind.Comment:
                this.writer.WriteComment(node.Value);
                break;
            case XdmNodeKind.ProcessingInstruction:
                this.writer.WriteProcessingInstruction(node.Name!.LocalName, node.Value);
                break;
            default:
                break;
        }
    }

    /// <summary>Carries an exception of the XML writer out of the transformation.</summary>
    internal sealed class HandlerException : Exception
    {
        internal HandlerException(Exception cause)
            : base(cause.Message, cause)
        {
        }
    }
}
