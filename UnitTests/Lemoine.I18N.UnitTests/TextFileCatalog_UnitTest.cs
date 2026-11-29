// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;
using NUnit.Framework;

namespace Lemoine.I18N.UnitTests
{
  /// <summary>
  /// Unit tests for the class <see cref="TextFileCatalog"/>: cultures of the catalog files
  /// </summary>
  [TestFixture]
  public class TextFileCatalog_UnitTest
  {
    string m_directory;

    [SetUp]
    public void SetUp ()
    {
      m_directory = Path.Combine (Path.GetTempPath (), "TextFileCatalog_UnitTest_" + Guid.NewGuid ().ToString ("N"));
      Directory.CreateDirectory (m_directory);
      File.WriteAllLines (Path.Combine (m_directory, "Catalog.txt"), new[] {
        "Part=Part",
        "Operation=Operation",
        "OnlyDefault=Only default",
      });
      File.WriteAllLines (Path.Combine (m_directory, "Catalog.fr.txt"), new[] {
        "Part=Pièce",
        "Operation=Opération",
      });
      // Overrides some translations of fr
      File.WriteAllLines (Path.Combine (m_directory, "Catalog.fr-FR.txt"), new[] {
        "Operation=Opération (France)",
      });
    }

    [TearDown]
    public void TearDown ()
    {
      Directory.Delete (m_directory, true);
    }

    /// <summary>
    /// The neutral culture fr gets the translations of Catalog.fr.txt
    /// (they were loaded as fr-FR, and not found for fr)
    /// </summary>
    [Test]
    public void TestNeutralCulture ()
    {
      var catalog = new TextFileCatalog ("Catalog", m_directory);
      var fr = CultureInfo.GetCultureInfo ("fr");
      Assert.Multiple (() => {
        Assert.That (catalog.GetString ("Part", fr), Is.EqualTo ("Pièce"));
        // Not the override of fr-FR
        Assert.That (catalog.GetString ("Operation", fr), Is.EqualTo ("Opération"));
        Assert.That (catalog.GetString ("OnlyDefault", fr), Is.EqualTo ("Only default"));
      });
    }

    /// <summary>
    /// A specific culture reads its own translations first, then the ones of its neutral culture,
    /// then the default ones
    /// </summary>
    [Test]
    public void TestSpecificCultureOverridesNeutralCulture ()
    {
      var catalog = new TextFileCatalog ("Catalog", m_directory);
      var frFR = CultureInfo.GetCultureInfo ("fr-FR");
      Assert.Multiple (() => {
        Assert.That (catalog.GetString ("Operation", frFR), Is.EqualTo ("Opération (France)"));
        Assert.That (catalog.GetString ("Part", frFR), Is.EqualTo ("Pièce"));
        Assert.That (catalog.GetString ("OnlyDefault", frFR), Is.EqualTo ("Only default"));
      });
    }

    /// <summary>
    /// Another specific culture of the same language falls back to the neutral culture
    /// </summary>
    [Test]
    public void TestOtherSpecificCulture ()
    {
      var catalog = new TextFileCatalog ("Catalog", m_directory);
      var frCH = CultureInfo.GetCultureInfo ("fr-CH");
      Assert.Multiple (() => {
        Assert.That (catalog.GetString ("Operation", frCH), Is.EqualTo ("Opération"));
        Assert.That (catalog.GetString ("Part", frCH), Is.EqualTo ("Pièce"));
      });
    }

    /// <summary>
    /// Same results through the catalogs of the web service (cached multi-catalog) and PulseCatalog
    /// </summary>
    [Test]
    public void TestThroughPulseCatalog ()
    {
      var multiCatalog = new MultiCatalog ();
      multiCatalog.Add (new TextFileCatalog ("Catalog", m_directory));
      var previousImplementation = PulseCatalog.Implementation;
      var previousCatalogCulture = PulseCatalog.CultureInfo;
      var previousUICulture = CultureInfo.CurrentUICulture;
      try {
        PulseCatalog.Implementation = new CachedCatalog (multiCatalog);
        PulseCatalog.CultureInfo = null; // The culture of the request: CurrentUICulture

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo ("fr");
        Assert.Multiple (() => {
          Assert.That (PulseCatalog.GetString ("Part", "Default"), Is.EqualTo ("Pièce"));
          Assert.That (PulseCatalog.GetString ("Operation", "Default"), Is.EqualTo ("Opération"));
          Assert.That (PulseCatalog.GetString ("Unknown", "Default"), Is.EqualTo ("Default"));
        });

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo ("fr-FR");
        Assert.Multiple (() => {
          Assert.That (PulseCatalog.GetString ("Part", "Default"), Is.EqualTo ("Pièce"));
          Assert.That (PulseCatalog.GetString ("Operation", "Default"), Is.EqualTo ("Opération (France)"));
        });
      }
      finally {
        CultureInfo.CurrentUICulture = previousUICulture;
        PulseCatalog.CultureInfo = previousCatalogCulture;
        PulseCatalog.Implementation = previousImplementation;
      }
    }
  }
}
