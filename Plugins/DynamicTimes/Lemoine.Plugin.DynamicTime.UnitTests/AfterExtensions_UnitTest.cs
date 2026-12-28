// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Core.Cache;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Extensions.ExtensionsProvider;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Extensions.Extension;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Applicable dynamic time, with a cache timeout of 1 minute
  /// </summary>
  class ApplicableDynamicTime : IDynamicTimeExtension
  {
    public static readonly TimeSpan CacheTimeout = TimeSpan.FromMinutes (1);

    public string Name => "ApplicableTest";

    public IMachine Machine { get; private set; }

    public bool UniqueInstance => true;

    public bool Initialize (IMachine machine, string parameter)
    {
      this.Machine = machine;
      return true;
    }

    public bool IsApplicable () => true;

    public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime) => DynamicTimeApplicableStatus.YesAtDateTime;

    public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit) => this.CreatePending ();

    public DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
      => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByResult (this, range1, range2);

    public TimeSpan GetCacheTimeout (IDynamicTimeResponse data) => CacheTimeout;
  }

  /// <summary>
  /// Not applicable dynamic time, with a cache timeout of 10 seconds
  /// </summary>
  class NotApplicableDynamicTime : IDynamicTimeExtension
  {
    public static readonly TimeSpan CacheTimeout = TimeSpan.FromSeconds (10);

    public string Name => "NotApplicableTest";

    public IMachine Machine { get; private set; }

    public bool UniqueInstance => true;

    public bool Initialize (IMachine machine, string parameter)
    {
      this.Machine = machine;
      return true;
    }

    public bool IsApplicable () => false;

    public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime) => DynamicTimeApplicableStatus.NoAtDateTime;

    public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit) => this.CreateNotApplicable ();

    public DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
      => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByResult (this, range1, range2);

    public TimeSpan GetCacheTimeout (IDynamicTimeResponse data) => CacheTimeout;
  }

  /// <summary>
  /// Unit tests for <see cref="Lemoine.Plugin.AfterDynamicTime.After"/>: both the redirect and the after extensions are considered
  /// </summary>
  [TestFixture]
  [NonParallelizable] // Extension manager
  public class AfterExtensions_UnitTest : Lemoine.UnitTests.WithMinuteTimeStamp
  {
    const string APPLICABLE = "ApplicableTest";
    const string NOT_APPLICABLE = "NotApplicableTest";
    const string UNKNOWN = "UnknownTest";

    public AfterExtensions_UnitTest ()
      : base (new DateTime (2016, 04, 01, 00, 00, 00, DateTimeKind.Utc))
    {
    }

    void RunTest (string redirectName, string afterName, bool afterNotApplicableOk, Action<Lemoine.Plugin.AfterDynamicTime.After> test)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var extensionsProvider = new AdditionalExtensionsOnlyProvider ();
          Lemoine.Extensions.ExtensionManager.Initialize (extensionsProvider, force: true);
          extensionsProvider.Add (typeof (ApplicableDynamicTime));
          extensionsProvider.Add (typeof (NotApplicableDynamicTime));

          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          var extension = new Lemoine.Plugin.AfterDynamicTime.After ();
          extension.SetTestConfiguration ($$"""
            {
              "Name": "Test",
              "RedirectName": "{{redirectName}}",
              "AfterName": "{{afterName}}",
              "AfterNotApplicableOk": {{(afterNotApplicableOk ? "true" : "false")}}
            }
            """);
          Assert.That (extension.Initialize (machine, null), Is.True);
          test (extension);
        }
        finally {
          Lemoine.Extensions.ExtensionManager.ClearDeactivate ();
          Lemoine.Extensions.ExtensionManager.ClearAdditionalExtensions ();
          transaction.Rollback ();
        }
      }
    }

    [TestCase (APPLICABLE, APPLICABLE, true)]
    [TestCase (APPLICABLE, NOT_APPLICABLE, false)]
    [TestCase (NOT_APPLICABLE, APPLICABLE, false)]
    [TestCase (APPLICABLE, UNKNOWN, false)]
    public void TestIsApplicable (string redirectName, string afterName, bool expected)
    {
      RunTest (redirectName, afterName, true, extension => {
        Assert.That (extension.IsApplicable (), Is.EqualTo (expected));
      });
    }

    [TestCase (APPLICABLE, NOT_APPLICABLE, false, DynamicTimeApplicableStatus.NoAtDateTime)]
    [TestCase (APPLICABLE, NOT_APPLICABLE, true, DynamicTimeApplicableStatus.Pending)]
    [TestCase (NOT_APPLICABLE, APPLICABLE, false, DynamicTimeApplicableStatus.Pending)]
    [TestCase (APPLICABLE, UNKNOWN, false, DynamicTimeApplicableStatus.Never)]
    public void TestIsApplicableAt (string redirectName, string afterName, bool afterNotApplicableOk, DynamicTimeApplicableStatus expected)
    {
      RunTest (redirectName, afterName, afterNotApplicableOk, extension => {
        Assert.That (extension.IsApplicableAt (T (1)), Is.EqualTo (expected));
      });
    }

    /// <summary>
    /// The shortest cache timeout is considered
    /// </summary>
    [TestCase (APPLICABLE, NOT_APPLICABLE)]
    [TestCase (NOT_APPLICABLE, APPLICABLE)]
    public void TestCacheTimeout (string redirectName, string afterName)
    {
      RunTest (redirectName, afterName, true, extension => {
        Assert.That (extension.GetCacheTimeout (extension.CreatePending ()), Is.EqualTo (NotApplicableDynamicTime.CacheTimeout));
      });
    }

    /// <summary>
    /// Default cache timeout when one of the extensions is not registered
    /// </summary>
    [TestCase (APPLICABLE, UNKNOWN)]
    [TestCase (UNKNOWN, APPLICABLE)]
    public void TestCacheTimeoutNoExtension (string redirectName, string afterName)
    {
      var defaultTimeout = CacheTimeOut.Config.GetTimeSpan ();
      Assert.That (defaultTimeout, Is.Not.EqualTo (ApplicableDynamicTime.CacheTimeout), "the test would not be relevant");
      RunTest (redirectName, afterName, true, extension => {
        Assert.That (extension.GetCacheTimeout (extension.CreatePending ()), Is.EqualTo (defaultTimeout));
      });
    }
  }
}
