// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Extensions.ExtensionsProvider;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Extensions.Extension;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Unit tests for <see cref="IDynamicTimeExtension.AreEquivalent"/>
  /// </summary>
  [TestFixture]
  [NonParallelizable] // Static events
  public class DynamicTimeEquivalence_UnitTest : Lemoine.UnitTests.WithMinuteTimeStamp
  {
    public DynamicTimeEquivalence_UnitTest ()
      : base (new DateTime (2016, 04, 01, 00, 00, 00, DateTimeKind.Utc))
    {
    }

    /// <summary>
    /// Run a test with the test dynamic times in a transaction that is rolled back
    /// </summary>
    void RunTest (Action<IMonitoredMachine> test)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var extensionsProvider = new AdditionalExtensionsOnlyProvider ();
          Lemoine.Extensions.ExtensionManager.Initialize (extensionsProvider, force: true);
          extensionsProvider.Add (typeof (EventADynamicTime));
          extensionsProvider.Add (typeof (EventBDynamicTime));
          extensionsProvider.Add (typeof (EventAByResultDynamicTime));

          test (ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2));
        }
        finally {
          Lemoine.Extensions.ExtensionManager.ClearDeactivate ();
          Lemoine.Extensions.ExtensionManager.ClearAdditionalExtensions ();
          transaction.Rollback ();
        }
      }
    }

    static DynamicTimeEquivalence AreEquivalent (string name, IMachine machine, UtcDateTimeRange range1, UtcDateTimeRange range2)
    {
      var result = Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalent (name, machine, range1, range2);
      Assert.That (Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalent (name, machine, range2, range1), Is.EqualTo (result), "not symmetric");
      return result;
    }

    /// <summary>
    /// No event is known yet, and the events are known until T(3)
    /// </summary>
    [Test]
    public void TestByHintPending ()
    {
      RunTest (machine => {
        EventADynamicTime.EventSource.Set (T (3));
        Assert.Multiple (() => {
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (1)), Is.EqualTo (DynamicTimeEquivalence.Yes), "same range");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (2)), Is.EqualTo (DynamicTimeEquivalence.Yes), "t1 < t2 < t3");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (3)), Is.EqualTo (DynamicTimeEquivalence.Pending), "start at the hint");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (4)), Is.EqualTo (DynamicTimeEquivalence.Pending), "start after the hint");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (2, 10)), Is.EqualTo (DynamicTimeEquivalence.Pending), "different limits");
          Assert.That (AreEquivalent ("EventA+", machine, R (0, 1), R (0.5, 2)), Is.EqualTo (DynamicTimeEquivalence.Yes), "from the end");
          Assert.That (AreEquivalent ("EventA+", machine, R (0, 1), R (0, 4)), Is.EqualTo (DynamicTimeEquivalence.Pending), "from the end, after the hint");
        });
      });
    }

    /// <summary>
    /// At least one event is known
    /// </summary>
    [Test]
    public void TestByHintKnown ()
    {
      RunTest (machine => {
        EventADynamicTime.EventSource.Set (T (8), T (3), T (6));
        Assert.Multiple (() => {
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (2)), Is.EqualTo (DynamicTimeEquivalence.Yes), "same event");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (4)), Is.EqualTo (DynamicTimeEquivalence.No), "event in between");
          Assert.That (AreEquivalent ("EventA", machine, R (1), R (7)), Is.EqualTo (DynamicTimeEquivalence.Pending), "one is not known yet");
        });
      });
    }

    [Test]
    public void TestByResult ()
    {
      RunTest (machine => {
        EventADynamicTime.EventSource.Set (T (8), T (3), T (6));
        Assert.Multiple (() => {
          Assert.That (AreEquivalent ("EventAByResult", machine, R (1), R (2)), Is.EqualTo (DynamicTimeEquivalence.Yes), "same event");
          Assert.That (AreEquivalent ("EventAByResult", machine, R (1), R (4)), Is.EqualTo (DynamicTimeEquivalence.No), "event in between");
          Assert.That (AreEquivalent ("EventAByResult", machine, R (6), R (7)), Is.EqualTo (DynamicTimeEquivalence.Pending), "not known yet, the hint is not considered");
          Assert.That (AreEquivalent ("EventAByResult", machine, R (7), R (7)), Is.EqualTo (DynamicTimeEquivalence.Yes), "same range");
        });
      });
    }

    [Test]
    public void TestUnknownName ()
    {
      RunTest (machine => {
        Assert.That (() => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalent ("Unknown", machine, R (1), R (2)),
          Throws.TypeOf<Lemoine.Business.DynamicTimes.NoDynamicTime> ());
      });
    }

    [Test]
    public void TestCombine ()
    {
      var yes = DynamicTimeEquivalence.Yes;
      var no = DynamicTimeEquivalence.No;
      var pending = DynamicTimeEquivalence.Pending;
      Assert.Multiple (() => {
        Assert.That (Lemoine.Business.DynamicTimes.DynamicTime.Combine (new[] { yes, yes }), Is.EqualTo (yes));
        Assert.That (Lemoine.Business.DynamicTimes.DynamicTime.Combine (new[] { yes, pending }), Is.EqualTo (pending));
        Assert.That (Lemoine.Business.DynamicTimes.DynamicTime.Combine (new[] { pending, no }), Is.EqualTo (no));
      });
    }

    /// <summary>
    /// AfterDynamicTime: the redirect dynamic time EventB is requested after EventA
    /// </summary>
    [TestCase (""","AfterNotApplicableOk": false""", DynamicTimeEquivalence.Yes)]
    [TestCase (""","AfterNotApplicableOk": true""", DynamicTimeEquivalence.Pending)]
    [TestCase (""","AfterNotApplicableOk": false,"AfterMaxDuration": "0:10:00" """, DynamicTimeEquivalence.Pending)]
    public void TestAfter (string options, DynamicTimeEquivalence expected)
    {
      RunTest (machine => {
        // The next EventA is the same from T(1) and T(2), but there may be an EventB between T(1) and T(2)
        EventADynamicTime.EventSource.Set (T (3));
        EventBDynamicTime.EventSource.Set (T (1.5));
        var extension = new Lemoine.Plugin.AfterDynamicTime.After ();
        extension.SetTestConfiguration ("""{"Name": "Test", "RedirectName": "EventB", "AfterName": "EventA" """ + options + "}");
        Assert.That (extension.Initialize (machine, null), Is.True);
        Assert.That (extension.AreEquivalent (R (1), R (2)), Is.EqualTo (expected));
      });
    }
  }
}
