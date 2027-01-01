// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulse.Web.WebApp;

namespace Pulse.Web.UnitTests.WebApp
{
  /// <summary>
  /// Unit tests of the check and of the replacement of the drawing of the plant page
  /// </summary>
  public class PlantSvg_UnitTest
  {
    const string NS = """xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:atsora="http://www.atsora.io/plantview" xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape" """;

    static async Task<string> NormalizeAsync (string svg, int maxSize = 100000)
    {
      using var stream = new MemoryStream (Encoding.UTF8.GetBytes (svg));
      return Encoding.UTF8.GetString (await PlantSvg.NormalizeAsync (stream, maxSize));
    }

    static string Svg (string content) => $"<svg {NS}>{content}</svg>";

    /// <summary>
    /// The attributes of the plant page, the metadata of Inkscape and the embedded images are kept
    /// </summary>
    [Test]
    public async Task TestKept ()
    {
      var result = await NormalizeAsync ("<?xml version=\"1.0\"?><!-- x -->" + Svg ("""
        <inkscape:grid id="g"/><style>.a { fill: red }</style>
        <image xlink:href="data:image/png;base64,AAAA"/><use href="#a"/>
        <rect class="machine" atsora:machine-id="2" atsora:display="oee"/>
        """));
      Assert.Multiple (() => {
        Assert.That (result, Does.StartWith ("<svg"));
        Assert.That (result, Does.Contain ("atsora:machine-id=\"2\""));
        Assert.That (result, Does.Contain ("atsora:display=\"oee\""));
        Assert.That (result, Does.Contain ("data:image/png;base64,AAAA"));
        Assert.That (result, Does.Contain ("inkscape:grid"));
      });
    }

    /// <summary>
    /// What an HTML parser reads differently is removed
    /// </summary>
    [Test]
    public async Task TestHtmlParserDifferences ()
    {
      var result = await NormalizeAsync (Svg ("<!--><img src=x onerror=alert(1)>--><?a ><img src=x onerror=alert(2)>?><title><![CDATA[><img src=x onerror=alert(3)>]]></title>"));
      Assert.Multiple (() => {
        Assert.That (result, Does.Not.Contain ("<img"));
        Assert.That (result, Does.Not.Contain ("CDATA"));
        Assert.That (result, Does.Not.Contain ("<!--"));
      });
    }

    /// <summary>
    /// A drawing that is not safe is refused
    /// </summary>
    /// <param name="content"></param>
    [TestCase ("<script>alert(1)</script>")]
    [TestCase ("<SCRIPT>alert(1)</SCRIPT>")]
    [TestCase ("<foreignObject/>")]
    [TestCase ("<rect onload=\"alert(1)\"/>")]
    [TestCase ("<rect ONCLICK=\"alert(1)\"/>")]
    [TestCase ("<a href=\"javascript:alert(1)\"/>")]
    [TestCase ("<a xlink:href=\" java&#10;script:alert(1)\"/>")]
    [TestCase ("<image href=\"http://example.com/a.png\"/>")]
    [TestCase ("<image href=\"data:image/svg+xml;base64,AAAA\"/>")]
    [TestCase ("<a><set attributeName=\"xlink:href\" to=\"javascript:alert(1)\"/></a>")]
    [TestCase ("<img xmlns=\"http://www.w3.org/1999/xhtml\" src=\"x\"/>")]
    [TestCase ("<style>@import url(http://example.com)</style>")]
    public void TestRefused (string content)
    {
      Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync (Svg (content)));
    }

    /// <summary>
    /// Not an SVG file, a DTD, or a file that is too big
    /// </summary>
    [Test]
    public void TestInvalid ()
    {
      Assert.Multiple (() => {
        Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync (""));
        Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync ("<svg/>"));
        Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync ("<html xmlns=\"http://www.w3.org/2000/svg\"/>"));
        Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync ($"<!DOCTYPE svg [<!ENTITY a \"b\">]>{Svg ("&a;")}"));
        Assert.ThrowsAsync<InvalidPlantSvgException> (() => NormalizeAsync (Svg ("<rect/>"), 10));
      });
    }

    /// <summary>
    /// The previous drawings are kept, at most 10, and the other files are not touched
    /// </summary>
    [Test]
    public async Task TestReplace ()
    {
      var directory = Directory.CreateDirectory (Path.Combine (Path.GetTempPath (), $"plant-{Guid.NewGuid ():N}"));
      try {
        var icon = Path.Combine (directory.FullName, "plant-icon.svg");
        File.WriteAllText (icon, "icon");
        var plantFile = new PlantFile (directory.FullName);

        Assert.That (await plantFile.ReplaceAsync (Encoding.UTF8.GetBytes ("0")), Is.Null);
        string backup = null;
        for (var i = 1; i <= 12; i++) {
          backup = await plantFile.ReplaceAsync (Encoding.UTF8.GetBytes (i.ToString ()));
          await Task.Delay (5); // The name of the backup is in ms
        }

        Assert.Multiple (() => {
          Assert.That (File.ReadAllText (plantFile.Path), Is.EqualTo ("12"));
          Assert.That (File.ReadAllText (Path.Combine (directory.FullName, backup)), Is.EqualTo ("11"));
          Assert.That (File.ReadAllText (icon), Is.EqualTo ("icon"));
          Assert.That (directory.GetFiles ().Count (), Is.EqualTo (12)); // plant.svg, plant-icon.svg, 10 backups
        });
      }
      finally {
        directory.Delete (true);
      }
    }
  }
}
