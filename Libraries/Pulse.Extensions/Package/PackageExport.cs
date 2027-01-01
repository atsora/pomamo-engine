// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lemoine.Core.Log;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Lemoine.Extensions.Package
{
  /// <summary>
  /// Export the configuration of a package from the database, with all its plugins,
  /// in the JSON format that is read by <see cref="PackageFile"/>
  /// </summary>
  public static class PackageExport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (PackageExport).FullName);

    /// <summary>
    /// Export a package, given its identifier
    /// </summary>
    /// <param name="packageIdentifier">not null and not empty</param>
    /// <param name="asciiOnly">escape the non-ASCII characters, when the encoding of the output is not known</param>
    /// <returns>indented JSON</returns>
    /// <exception cref="ArgumentException">there is no such package in the database</exception>
    /// <exception cref="InvalidDataException">the parameters of a plugin are not valid JSON</exception>
    public static async Task<string> ExportAsync (string packageIdentifier, bool asciiOnly = false)
    {
      if (string.IsNullOrEmpty (packageIdentifier)) {
        log.Fatal ("ExportAsync: packageIdentifier is null or empty");
        throw new ArgumentNullException (nameof (packageIdentifier));
      }

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginReadOnlyTransaction ("Extensions.Package.Export")) {
        var package = await ModelDAOHelper.DAOFactory.PackageDAO.FindByIdentifyingNameAsync (packageIdentifier);
        if (package is null) {
          log.Error ($"ExportAsync: package {packageIdentifier} does not exist in database");
          throw new ArgumentException ($"the package {packageIdentifier} does not exist");
        }
        var associations = await ModelDAOHelper.DAOFactory.PackagePluginAssociationDAO.FindByPackageAsync (package);
        return ToJson (CreateDefinition (package, associations), asciiOnly);
      }
    }

    /// <summary>
    /// Create the definition of a package from its configuration in the database
    /// </summary>
    /// <param name="package">not null</param>
    /// <param name="associations">not null, plugin instances of the package, with their plugin</param>
    /// <returns></returns>
    /// <exception cref="InvalidDataException">the parameters of a plugin are not valid JSON</exception>
    public static PackageDefinition CreateDefinition (IPackage package, IEnumerable<IPackagePluginAssociation> associations)
    {
      var tags = package.GetTags ();
      return new PackageDefinition {
        Identifier = package.IdentifyingName,
        Name = package.Name,
        Description = package.Description,
        Tags = tags.Any () ? tags : null,
        Version = package.NumVersion,
        Plugins = associations
          .GroupBy (a => a.Plugin.IdentifyingName)
          .OrderBy (g => g.Key, StringComparer.Ordinal)
          .Select (g => new PluginDescription {
            Name = g.Key,
            Instances = g
              .OrderBy (a => a.Name ?? "", StringComparer.Ordinal)
              .Select (CreateInstance)
              .ToList ()
          })
          .ToList ()
      };
    }

    static PluginInstance CreateInstance (IPackagePluginAssociation association) => new PluginInstance {
      Name = association.Name ?? "",
      Active = association.Active ? (bool?)null : false,
      Parameters = ParseParameters (association)
    };

    static JToken ParseParameters (IPackagePluginAssociation association)
    {
      if (string.IsNullOrWhiteSpace (association.Parameters)) {
        return null;
      }
      try {
        // The dates are kept as they are written
        using (var reader = new JsonTextReader (new StringReader (association.Parameters)) { DateParseHandling = DateParseHandling.None }) {
          var parameters = JToken.ReadFrom (reader);
          while (reader.Read ()) {
            if (JsonToken.Comment != reader.TokenType) {
              throw new JsonReaderException ("unexpected text after the JSON");
            }
          }
          return JTokenType.Null == parameters.Type ? null : parameters;
        }
      }
      catch (JsonException ex) {
        log.Error ($"ParseParameters: invalid parameters {association.Parameters} in {association.Plugin.IdentifyingName}/{association.Name}", ex);
        throw new InvalidDataException ($"the parameters of the plugin {association.Plugin.IdentifyingName} \"{association.Name}\" are not valid JSON: {ex.Message}", ex);
      }
    }

    static string ToJson (PackageDefinition definition, bool asciiOnly) =>
      JsonConvert.SerializeObject (definition, Formatting.Indented, new JsonSerializerSettings {
        NullValueHandling = NullValueHandling.Ignore,
        StringEscapeHandling = asciiOnly ? StringEscapeHandling.EscapeNonAscii : StringEscapeHandling.Default
      });
  }
}
