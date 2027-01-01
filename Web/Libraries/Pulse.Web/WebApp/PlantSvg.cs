// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Check of the drawing of the plant page
  ///
  /// The plant page inserts the drawing in its document, with the HTML parser: a script in it would run
  /// with the rights of any user who displays the page
  /// </summary>
  internal static class PlantSvg
  {
    static readonly XNamespace SVG = "http://www.w3.org/2000/svg";

    /// <summary>
    /// Elements that run a script, load a content, or are not SVG ones for the HTML parser
    /// </summary>
    static readonly HashSet<string> FORBIDDEN_ELEMENTS = new HashSet<string> (StringComparer.OrdinalIgnoreCase) {
      "script", "foreignObject", "handler", "listener", "iframe", "frame", "frameset", "object", "embed", "applet",
      "meta", "base", "link", "form", "input", "button", "textarea", "select", "template", "math", "noscript",
      "audio", "video", "portal",
    };

    static readonly string[] ALLOWED_DATA_URLS = {
      "data:image/png", "data:image/jpeg", "data:image/jpg", "data:image/gif", "data:image/webp"
    };

    /// <summary>
    /// Check the drawing and write it again without what is read differently by an XML and an HTML parser
    /// (comments, processing instructions, CDATA sections)
    /// </summary>
    /// <param name="stream">not null</param>
    /// <param name="maxSize">maximum size in bytes</param>
    /// <returns></returns>
    /// <exception cref="InvalidPlantSvgException">The drawing is not valid or not safe</exception>
    public static async Task<byte[]> NormalizeAsync (Stream stream, int maxSize)
    {
      var content = await ReadAsync (stream, maxSize);

      XDocument document;
      try {
        var settings = new XmlReaderSettings {
          DtdProcessing = DtdProcessing.Prohibit,
          XmlResolver = null,
          IgnoreComments = true,
          IgnoreProcessingInstructions = true,
          Async = true,
        };
        using (var reader = XmlReader.Create (new MemoryStream (content), settings)) {
          document = await XDocument.LoadAsync (reader, LoadOptions.PreserveWhitespace, CancellationToken.None);
        }
      }
      catch (XmlException ex) {
        throw new InvalidPlantSvgException ("The drawing is not a valid SVG file", ex);
      }

      if (document.Root.Name != SVG + "svg") {
        throw new InvalidPlantSvgException ("The drawing is not an SVG file");
      }
      foreach (var element in document.Root.DescendantsAndSelf ()) {
        CheckElement (element);
      }
      foreach (var cdata in document.DescendantNodes ().OfType<XCData> ().ToList ()) {
        cdata.ReplaceWith (new XText (cdata.Value));
      }

      var output = new MemoryStream ();
      var writerSettings = new XmlWriterSettings {
        Encoding = new UTF8Encoding (false),
        OmitXmlDeclaration = true,
        Async = true,
      };
      using (var writer = XmlWriter.Create (output, writerSettings)) {
        await document.Root.WriteToAsync (writer, CancellationToken.None);
      }
      return output.ToArray ();
    }

    static async Task<byte[]> ReadAsync (Stream stream, int maxSize)
    {
      var content = new MemoryStream ();
      var buffer = new byte[81920];
      int read;
      while (0 < (read = await stream.ReadAsync (buffer, 0, buffer.Length))) {
        if (maxSize < content.Length + read) {
          throw new InvalidPlantSvgException ($"The drawing is too big, the maximum is {maxSize / 1024} KB");
        }
        content.Write (buffer, 0, read);
      }
      return content.ToArray ();
    }

    static void CheckElement (XElement element)
    {
      var name = element.Name.LocalName;
      if (FORBIDDEN_ELEMENTS.Contains (name)) {
        throw new InvalidPlantSvgException ($"The element {name} is not allowed in the drawing");
      }
      // For the HTML parser, the element of another namespace without prefix is an HTML one
      if (element.Name.Namespace != SVG && string.IsNullOrEmpty (element.GetPrefixOfNamespace (element.Name.Namespace))) {
        throw new InvalidPlantSvgException ($"The element {name} is not an SVG one");
      }
      if (name.Equals ("style", StringComparison.OrdinalIgnoreCase)) {
        CheckStyle (element.Value);
      }

      foreach (var attribute in element.Attributes ().Where (x => !x.IsNamespaceDeclaration)) {
        var attributeName = attribute.Name.LocalName;
        if (attributeName.StartsWith ("on", StringComparison.OrdinalIgnoreCase)) {
          throw new InvalidPlantSvgException ($"The attribute {attributeName} is not allowed in the drawing");
        }
        if (attributeName.Equals ("href", StringComparison.OrdinalIgnoreCase)
          || attributeName.Equals ("src", StringComparison.OrdinalIgnoreCase)) {
          CheckUrl (attribute.Value);
        }
        // <animate attributeName="href"> or <set>
        if (attributeName.Equals ("attributeName", StringComparison.OrdinalIgnoreCase)
          && (attribute.Value.Trim ().EndsWith ("href", StringComparison.OrdinalIgnoreCase)
            || attribute.Value.Trim ().StartsWith ("on", StringComparison.OrdinalIgnoreCase))) {
          throw new InvalidPlantSvgException ($"The animation of {attribute.Value} is not allowed in the drawing");
        }
        if (attributeName.Equals ("style", StringComparison.OrdinalIgnoreCase)) {
          CheckStyle (attribute.Value);
        }
      }
    }

    static void CheckUrl (string value)
    {
      // The browsers ignore the white spaces and the control characters in the scheme
      var url = new string (value.Where (c => ' ' < c).ToArray ());
      var allowed = 0 == url.Length
        || url.StartsWith ("#")
        || ALLOWED_DATA_URLS.Any (x => url.StartsWith (x + ";", StringComparison.OrdinalIgnoreCase));
      if (!allowed) {
        throw new InvalidPlantSvgException ("A link or an external image is not allowed in the drawing: an image must be embedded");
      }
    }

    static void CheckStyle (string css)
    {
      if (css.Contains ("@import", StringComparison.OrdinalIgnoreCase)
        || css.Contains ("javascript:", StringComparison.OrdinalIgnoreCase)) {
        throw new InvalidPlantSvgException ("An external style is not allowed in the drawing");
      }
    }
  }
}
