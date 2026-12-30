// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Lemoine.Extensions.Configuration.GuiBuilder;
using NUnit.Framework;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Check the data types of the configurations of all the plugins that are referenced by the test project
  ///
  /// Note: this file is also linked in the project Atsora.Plugin.DynamicTime.UnitTests of atracking-netapps
  /// </summary>
  [TestFixture]
  public class PluginConfigurationDataType_UnitTest
  {
    const string ADDITIONAL_ASSEMBLIES_KEY = "Extensions.AdditionalAssemblies";

    static IEnumerable<Type> GetConfigurationTypes () =>
      Directory.GetFiles (TestContext.CurrentContext.TestDirectory, "Lemoine.Plugin.*.dll")
        .Where (path => !path.EndsWith (".UnitTests.dll", StringComparison.InvariantCultureIgnoreCase))
        .Select (path => Assembly.Load (AssemblyName.GetAssemblyName (path)))
        .SelectMany (assembly => assembly.GetTypes ())
        .Where (type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
        .Where (type => typeof (Lemoine.Extensions.Configuration.IConfiguration).IsAssignableFrom (type))
        .Where (type => null != type.GetConstructor (Type.EmptyTypes));

    /// <summary>
    /// The data type of each parameter must exist, and the default value of the parameter must be readable:
    /// else the configuration panel can't be opened, or the parameters that follow it are not loaded
    /// </summary>
    [Test]
    public void TestDataTypes ()
    {
      // The data types that are associated to a database item (Machine, Reason...) are in Pulse.Extensions
      var previousAssemblies = Lemoine.Info.ConfigSet.LoadAndGet (ADDITIONAL_ASSEMBLIES_KEY, "");
      Lemoine.Info.ConfigSet.ForceValue (ADDITIONAL_ASSEMBLIES_KEY, ",Pulse.Extensions");
      try {
        var errors = new List<string> ();
        var checkedParameters = 0;
        foreach (var type in GetConfigurationTypes ()) {
          var configuration = Activator.CreateInstance (type);
          foreach (var property in type.GetProperties ()) {
            try {
              var attribute = property.GetCustomAttribute<PluginConfAttribute> ();
              if (attribute is null) {
                continue;
              }
              ++checkedParameters;
              // Do not read the items in the database
              if (attribute.DataType.GetType ().Assembly == typeof (PluginConfAttribute).Assembly) {
                attribute.DataType.GetConfigurationReader<object> (property) (configuration);
              }
            }
            catch (Exception ex) {
              errors.Add ($"{type.FullName}.{property.Name}: {ex.GetType ().Name} {ex.Message}");
            }
          }
        }
        TestContext.Out.WriteLine ($"{checkedParameters} valid parameters");
        Assert.Multiple (() => {
          Assert.That (checkedParameters, Is.GreaterThan (0));
          Assert.That (errors, Is.Empty);
        });
      }
      finally {
        Lemoine.Info.ConfigSet.ForceValue (ADDITIONAL_ASSEMBLIES_KEY, previousAssemblies);
      }
    }
  }
}
