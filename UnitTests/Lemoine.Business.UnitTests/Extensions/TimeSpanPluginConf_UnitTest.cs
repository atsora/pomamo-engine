// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Extensions.Configuration.GuiBuilder.DataTypes;
using NUnit.Framework;

namespace Lemoine.Business.UnitTests.Extensions
{
  /// <summary>
  /// Unit tests for the class <see cref="TimeSpanPluginConf"/>
  /// </summary>
  [TestFixture]
  public class TimeSpanPluginConf_UnitTest
  {
    class TestConfiguration
    {
      public TimeSpan? OptionalDuration { get; set; }

      public TimeSpan Duration { get; set; }
    }

    static object Read (string propertyName, bool optional, TestConfiguration configuration)
    {
      var property = typeof (TestConfiguration).GetProperty (propertyName);
      var dataType = new TimeSpanPluginConf { Optional = optional };
      return dataType.GetConfigurationReader<TestConfiguration> (property) (configuration);
    }

    static void Write (string propertyName, bool optional, TestConfiguration configuration, string v)
    {
      var property = typeof (TestConfiguration).GetProperty (propertyName);
      var dataType = new TimeSpanPluginConf { Optional = optional };
      dataType.GetConfigurationSetter<TestConfiguration> (property) (configuration, v);
    }

    /// <summary>
    /// An optional time span that is not set is displayed as an empty text, without any exception
    /// </summary>
    [Test]
    public void TestReadOptionalNotSet ()
    {
      Assert.That (Read ("OptionalDuration", true, new TestConfiguration ()), Is.EqualTo (""));
    }

    /// <summary>
    /// What is written is read back
    /// </summary>
    [TestCase ("OptionalDuration", true, "02:00:00")]
    [TestCase ("OptionalDuration", true, "1.00:00:30")]
    [TestCase ("OptionalDuration", true, "")]
    [TestCase ("Duration", false, "02:00:00")]
    public void TestRoundTrip (string propertyName, bool optional, string v)
    {
      var configuration = new TestConfiguration ();
      Write (propertyName, optional, configuration, v);
      Assert.That (Read (propertyName, optional, configuration), Is.EqualTo (v));
    }
  }
}
