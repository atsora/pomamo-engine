// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using Lemoine.Extensions.Extension;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Extensions.Database;
using Pulse.Extensions.Extension;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Check <see cref="IDynamicTimeExtension.AreEquivalent"/> with the real results of the dynamic times
  /// that may answer Yes before their result is known: the ones that compare the hints
  /// and the ones that redirect to other dynamic times
  /// </summary>
  [TestFixture]
  [NonParallelizable] // Static detection date/times and events
  public class PluginDynamicTimeEquivalence_UnitTest : Lemoine.UnitTests.WithMinuteTimeStamp
  {
    class OperationDetectionStatusExtension : IOperationDetectionStatusExtension
    {
      public static DateTime? OperationDetectionDateTime { get; set; }

      public bool UniqueInstance => true;

      public int OperationDetectionStatusPriority => 1;

      public DateTime? GetOperationDetectionDateTime () => OperationDetectionDateTime;

      public bool Initialize (IMachine machine) => true;
    }

    /// <summary>
    /// EventA, with the name the plugin SwitchByDetectedCyclesProduction redirects to when there is no cycle
    /// </summary>
    class NoCycleNextProductionStart : EventDynamicTimeExtension
    {
      protected override EventSource Source => EventADynamicTime.EventSource;

      public override string Name => "NoCycleNextProductionStart";
    }

    public PluginDynamicTimeEquivalence_UnitTest ()
      : base (new DateTime (2016, 04, 01, 00, 00, 00, DateTimeKind.Utc))
    {
    }

    [SetUp]
    public void SetUp ()
    {
      // The data of the tests is in the past
      foreach (var key in new[] {
        "CycleIsProduction.NextProductionStart.ApplicableTimeSpan",
        "DynamicTimesCycle.CycleEnd.ApplicableTimeSpan",
        "DynamicTimesCycle.NextCycleSameOperation.ApplicableTimeSpan",
        "DynamicTimesCycle.NextCycleStart.ApplicableTimeSpan" }) {
        Lemoine.Info.ConfigSet.ForceValue (key, TimeSpan.FromDays (365 * 100));
      }
    }

    [TearDown]
    public void TearDown ()
    {
      SetDetection (null);
      Lemoine.Info.ConfigSet.ResetForceValues ();
    }

    /// <summary>
    /// Ranges with the specified starts, without any end and with the specified end
    /// </summary>
    IList<UtcDateTimeRange> GetRanges (double end, params double[] starts)
      => starts.Select (x => R (x))
      .Concat (starts.Where (x => x < end).Select (x => R (x, end)))
      .ToList ();

    static Func<IMonitoredMachine, IDynamicTimeExtension> Creator<T> (string configuration = null, string parameter = null)
      where T : IDynamicTimeExtension, new()
      => machine => {
        var extension = new T ();
        if (null != configuration) {
          ((IConfigurable)extension).SetTestConfiguration (configuration);
        }
        Assert.That (extension.Initialize (machine, parameter), Is.True, "Initialize failed");
        return extension;
      };

    #region Machine modes
    static void AddFact (IMonitoredMachine machine, UtcDateTimeRange range, MachineModeId machineModeId)
    {
      var machineMode = ModelDAOHelper.DAOFactory.MachineModeDAO.FindById ((int)machineModeId);
      var fact = ModelDAOHelper.ModelFactory.CreateFact (machine, range.Lower.Value, range.Upper.Value, machineMode);
      ModelDAOHelper.DAOFactory.FactDAO.MakePersistent (fact);
    }

    /// <summary>
    /// Machine modes without any gap, one more at each step
    /// </summary>
    DynamicTimeEquivalenceChecker MachineModes (Func<IMonitoredMachine, IDynamicTimeExtension> create, params (double, double, MachineModeId)[] facts)
      => new DynamicTimeEquivalenceChecker {
        Steps = facts.Length,
        SetUp = (machine, step) => {
          foreach (var (begin, end, machineMode) in facts.Take (step)) {
            AddFact (machine, R (begin, end), machineMode);
          }
        },
        Create = create,
        Ranges = GetRanges (8, 1, 2, 4, 5, 7, 7.5),
      };

    readonly (double, double, MachineModeId)[] m_contiguous = new[] {
      (0.0, 3.0, MachineModeId.ManualActive),
      (3.0, 6.0, MachineModeId.ManualActive),
      (6.0, 9.0, MachineModeId.Inactive),
      (9.0, 12.0, MachineModeId.Machining),
      (12.0, 15.0, MachineModeId.Inactive),
    };

    /// <summary>
    /// With a gap between 3 and 4.5
    /// </summary>
    readonly (double, double, MachineModeId)[] m_gap = new[] {
      (0.0, 3.0, MachineModeId.ManualActive),
      (4.5, 6.0, MachineModeId.ManualActive),
      (6.0, 9.0, MachineModeId.Inactive),
      (9.0, 12.0, MachineModeId.Machining),
      (12.0, 15.0, MachineModeId.Inactive),
    };

    [TestCase (false)]
    [TestCase (true)]
    public void TestNextMachineMode (bool gap)
      => MachineModes (Creator<Lemoine.Plugin.SameMachineMode.NextMachineMode> (), gap ? m_gap : m_contiguous).Check ();

    [TestCase (false)]
    [TestCase (true)]
    public void TestNextActiveMachineMode (bool gap)
      => MachineModes (Creator<Lemoine.Plugin.SameMachineMode.NextActiveMachineMode> (), gap ? m_gap : m_contiguous).Check ();

    [TestCase (false)]
    [TestCase (true)]
    public void TestManualReasonEnd (bool gap)
      => MachineModes (Creator<Lemoine.Plugin.SameMachineMode.ManualReasonEnd> (), gap ? m_gap : m_contiguous).Check ();

    const string ACTIVITY = """{"NamePrefix": "", "Manual": true}""";
    static readonly string ACTIVITY_IGNORE_SHORT = $$"""
      {"NamePrefix": "", "Manual": true, "IgnoreShortMachineModeIds": [{{(int)MachineModeId.Inactive}}], "IgnoreShortMaximumDuration": "0:02:00"}
      """;

    [TestCase (false)]
    [TestCase (true)]
    public void TestActivityNextProductionEnd (bool gap)
      => MachineModes (Creator<Lemoine.Plugin.ActivityIsProduction.NextProductionEnd> (ACTIVITY), gap ? m_gap : m_contiguous).Check ();

    [TestCase (false)]
    [TestCase (true)]
    public void TestActivityNextProductionStart (bool gap)
      => MachineModes (Creator<Lemoine.Plugin.ActivityIsProduction.NextProductionStart> (ACTIVITY), gap ? m_gap : m_contiguous).Check ();

    /// <summary>
    /// The start may be in a short period that is ignored
    /// </summary>
    readonly (double, double, MachineModeId)[] m_short = new[] {
      (0.0, 3.0, MachineModeId.ManualActive),
      (3.0, 4.5, MachineModeId.Inactive),
      (4.5, 6.0, MachineModeId.ManualActive),
      (6.0, 9.0, MachineModeId.Inactive),
      (9.0, 12.0, MachineModeId.Machining),
      (12.0, 15.0, MachineModeId.Inactive),
    };

    /// <summary>
    /// With a limit after the short period, in it, at its start and before it
    /// </summary>
    [Test]
    public void TestActivityNextProductionEndIgnoreShort ([Values (8, 5, 4, 3.25, 3, 2.5)] double end)
    {
      var checker = MachineModes (Creator<Lemoine.Plugin.ActivityIsProduction.NextProductionEnd> (ACTIVITY_IGNORE_SHORT), m_short);
      checker.Ranges = GetRanges (end, 1, 2, 3.5, 4, 5, 7);
      checker.Check ();
    }

    /// <summary>
    /// The result with a limit is the result without any limit if it is in the limit, else NoData
    /// </summary>
    [Test]
    public void TestActivityNextProductionEndIgnoreShortLimit ([Values (3, 3.25, 4, 4.5, 5, 6, 6.25, 8)] double end)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          foreach (var (begin, factEnd, machineMode) in m_short) {
            AddFact (machine, R (begin, factEnd), machineMode);
          }
          ModelDAOHelper.DAOFactory.Flush ();
          var extension = Creator<Lemoine.Plugin.ActivityIsProduction.NextProductionEnd> (ACTIVITY_IGNORE_SHORT) (machine);
          foreach (var start in new[] { 0.5, 2.5 }) {
            var response = extension
              .Get (T (start), R (start), new UtcDateTimeRange (new LowerBound<DateTime> (null), T (end), false, true));
            Assert.Multiple (() => {
              Assert.That (response.NotApplicable, Is.False);
              Assert.That (response.NoData, Is.EqualTo (end < 6));
              Assert.That (response.Final, Is.EqualTo (end < 6 ? (DateTime?)null : T (6)));
            });
          }
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    [Test]
    public void TestActivityNextProductionStartIgnoreShort ()
      => MachineModes (Creator<Lemoine.Plugin.ActivityIsProduction.NextProductionStart> (ACTIVITY_IGNORE_SHORT), m_short).Check ();

    /// <summary>
    /// With a maximum duration or some start-up machine modes, the result depends on the start
    /// </summary>
    [TestCase (""","StartUpMachineModeIds": []""", true)]
    [TestCase (""","MaxDuration": "0:06:00", "StartUpMachineModeIds": []""", false)]
    [TestCase (""","StartUpMachineModeIds": [STARTUP]""", false)]
    public void TestNextSpecificMachineMode (string options, bool yesBeforeResult)
    {
      var configuration = $$"""
        {"Name": "Test", "EndMachineModeIds": [{{(int)MachineModeId.Error}}], "CancelMachineModeIds": [{{(int)MachineModeId.Machining}}]
        """ + options.Replace ("STARTUP", ((int)MachineModeId.Machining).ToString ()) + "}";
      var checker = MachineModes (Creator<Lemoine.Plugin.NextSpecificMachineMode.NextSpecificMachineMode> (configuration),
        (0, 1.5, MachineModeId.Machining),
        (1.5, 3, MachineModeId.Inactive),
        (3, 6, MachineModeId.Inactive),
        (6, 6.5, MachineModeId.Error),
        (6.5, 9, MachineModeId.Inactive),
        (9, 12, MachineModeId.Machining));
      checker.YesBeforeResult = yesBeforeResult;
      checker.Check ();
    }
    #endregion // Machine modes

    #region Cnc values
    DynamicTimeEquivalenceChecker CncValues (Func<IMonitoredMachine, IDynamicTimeExtension> create)
      => new DynamicTimeEquivalenceChecker {
        Steps = 6,
        SetUp = (machine, step) => {
          var field = ModelDAOHelper.DAOFactory.FieldDAO.FindById ((int)FieldId.DryRun);
          var values = new[] { false, true, true, false, true, false };
          for (int i = 0; i < step; ++i) {
            var cncValue = ModelDAOHelper.ModelFactory.CreateCncValue (machine.MainMachineModule, field, T (2 * i));
            cncValue.End = T (2 * i + 2);
            cncValue.Value = values[i];
            ModelDAOHelper.DAOFactory.CncValueDAO.MakePersistent (cncValue);
          }
        },
        Create = create,
        Ranges = GetRanges (8, 0.5, 1, 2, 3, 5, 7),
      };

    static readonly string CNC_VALUE_CONDITION = $$"""{"NamePrefix": "Test", "FieldId": {{(int)FieldId.DryRun}}, "RegexCondition": "True"}""";

    [Test]
    public void TestAfterEndCncValue ()
      => CncValues (Creator<Lemoine.Plugin.CncValueTime.AfterEndCncValue> (CNC_VALUE_CONDITION)).Check ();

    [Test]
    public void TestAfterStartCncValue ()
      => CncValues (Creator<Lemoine.Plugin.CncValueTime.AfterStartCncValue> (CNC_VALUE_CONDITION)).Check ();

    /// <summary>
    /// The value matches from 8. The last known value ends at 8 first:
    /// with the limit 8, that is inclusive, the result must remain pending until the next value is known.
    /// The returned hint is used in the next request, as the analysis does
    /// </summary>
    [TestCase (8, true, true)]
    [TestCase (8, false, true)]
    [TestCase (8, true, false)]
    [TestCase (7.5, true, true)]
    public void TestAfterStartCncValueAtLimit (double end, bool inclusive, bool match)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          var field = ModelDAOHelper.DAOFactory.FieldDAO.FindById ((int)FieldId.DryRun);
          void AddCncValue (double begin, double cncValueEnd, bool v)
          {
            var cncValue = ModelDAOHelper.ModelFactory.CreateCncValue (machine.MainMachineModule, field, T (begin));
            cncValue.End = T (cncValueEnd);
            cncValue.Value = v;
            ModelDAOHelper.DAOFactory.CncValueDAO.MakePersistent (cncValue);
            ModelDAOHelper.DAOFactory.Flush ();
          }
          var extension = Creator<Lemoine.Plugin.CncValueTime.AfterStartCncValue> (CNC_VALUE_CONDITION) (machine);
          var limit = new UtcDateTimeRange (new LowerBound<DateTime> (null), T (end), false, inclusive);

          AddCncValue (6, 8, false);
          var response = extension.Get (T (7), new UtcDateTimeRange ("(,)"), limit);
          if (!inclusive || (end < 8)) {
            Assert.That (response.NoData, Is.True);
            return;
          }
          Assert.That (response.IsPending (), Is.True);
          Assert.That (response.Hint.Lower.Value, Is.EqualTo (T (8)));
          response = extension.Get (T (7), response.Hint, limit);
          Assert.That (response.IsPending (), Is.True, "with the hint");

          var hint = response.Hint;
          AddCncValue (8, 10, match);
          foreach (var h in new[] { new UtcDateTimeRange ("(,)"), hint }) {
            response = extension.Get (T (7), h, limit);
            Assert.That (response.NoData, Is.EqualTo (!match), $"hint {h}");
            Assert.That (response.Final, Is.EqualTo (match ? T (8) : (DateTime?)null), $"hint {h}");
          }
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    [Test]
    public void TestNextCncValue ()
      => CncValues (Creator<Lemoine.Plugin.SameCncValue.NextCncValue> (parameter: ((int)FieldId.DryRun).ToString ())).Check ();
    #endregion // Cnc values

    #region Cycles and sequences
    static void SetDetection (DateTime? dateTime)
    {
      CycleDetectionStatusExtension.SetCycleDetectionDateTime (dateTime);
      OperationDetectionStatusExtension.OperationDetectionDateTime = dateTime;
    }

    static readonly Type[] s_detectionExtensions = new[] { typeof (CycleDetectionStatusExtension), typeof (OperationDetectionStatusExtension) };

    static IOperationSlot CreateOperationSlot (IMachine machine, int operationId, UtcDateTimeRange range)
    {
      var operation = ModelDAOHelper.DAOFactory.OperationDAO.FindById (operationId);
      var operationSlot = ModelDAOHelper.ModelFactory
        .CreateOperationSlot (machine, operation, null, null, null, null, null, null, range);
      ModelDAOHelper.DAOFactory.OperationSlotDAO.MakePersistent (operationSlot);
      return operationSlot;
    }

    static IOperationCycle CreateCycle (IMachine machine, IOperationSlot operationSlot, DateTime begin, DateTime? end)
    {
      var cycle = ModelDAOHelper.ModelFactory.CreateOperationCycle (machine);
      cycle.OperationSlot = operationSlot;
      cycle.SetRealBegin (begin);
      if (end.HasValue) {
        cycle.SetRealEnd (end.Value);
        cycle.Full = true;
      }
      ModelDAOHelper.DAOFactory.OperationCycleDAO.MakePersistent (cycle);
      return cycle;
    }

    /// <summary>
    /// Cycles 3-6 (operation 1) and 10-12 (operation 2)
    ///
    /// At step 3, the first cycle is still active and the detection is completed until 5.5
    /// </summary>
    DynamicTimeEquivalenceChecker Cycles (Func<IMonitoredMachine, IDynamicTimeExtension> create, bool yesBeforeResult)
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = s_detectionExtensions,
        Steps = 5,
        SetUp = (machine, step) => {
          SetDetection (step switch { 1 => T (1.5), 2 => T (3.5), 3 => T (5.5), 4 => T (8), _ => T (30) });
          var operationSlot1 = CreateOperationSlot (machine, 1, R (-30, 8));
          var operationSlot2 = CreateOperationSlot (machine, 2, R (8, 40));
          CreateCycle (machine, operationSlot1, T (-20), T (-10)); // For IsApplicable
          if (step is 2 or 3) {
            CreateCycle (machine, operationSlot1, T (3), null);
          }
          if (4 <= step) {
            CreateCycle (machine, operationSlot1, T (3), T (6));
          }
          if (5 <= step) {
            CreateCycle (machine, operationSlot2, T (10), T (12));
          }
        },
        Create = create,
        Ranges = GetRanges (11, 0.5, 1, 2, 4, 5, 7, 9),
        YesBeforeResult = yesBeforeResult,
      };

    [Test]
    public void TestCycleNextProductionEnd ()
      => Cycles (Creator<Lemoine.Plugin.CycleIsProduction.NextProductionEnd> ("{}"), true).Check ();

    [Test]
    public void TestCycleNextProductionStart ()
      => Cycles (Creator<Lemoine.Plugin.CycleIsProduction.NextProductionStart> ("{}"), true).Check ();

    [Test]
    public void TestCycleEnd ()
      => Cycles (Creator<Lemoine.Plugin.DynamicTimesCycle.CycleEnd> (), true).Check ();

    [Test]
    public void TestNextCycleStart ()
      => Cycles (Creator<Lemoine.Plugin.DynamicTimesCycle.NextCycleStart> (), false).Check ();

    [Test]
    public void TestNextCycleSameOperation ()
      => Cycles (Creator<Lemoine.Plugin.DynamicTimesCycle.NextCycleSameOperation> (), false).Check ();

    /// <summary>
    /// The operation changes at 5.5 in a cycle that starts at 3 and whose end is not detected:
    /// its end is estimated to 5.5 once the next cycle is detected at 10, after the cycle detection date/time that was 9
    ///
    /// If the operation change is not known yet, the operation detection date/time is only 4.5
    /// </summary>
    DynamicTimeEquivalenceChecker OperationChange (Func<IMonitoredMachine, IDynamicTimeExtension> create, bool operationKnown)
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = s_detectionExtensions,
        Steps = 2,
        SetUp = (machine, step) => {
          SetDetection (1 == step ? T (9) : T (30));
          if ((1 == step) && !operationKnown) {
            OperationDetectionStatusExtension.OperationDetectionDateTime = T (4.5);
            var operationSlot = CreateOperationSlot (machine, 1, R (-30));
            CreateCycle (machine, operationSlot, T (-20), T (-10)); // For IsApplicable
            CreateCycle (machine, operationSlot, T (3), null);
            return;
          }
          var operationSlot1 = CreateOperationSlot (machine, 1, R (-30, 5.5));
          var operationSlot2 = CreateOperationSlot (machine, 2, R (5.5, 40));
          CreateCycle (machine, operationSlot1, T (-20), T (-10)); // For IsApplicable
          var cycle = CreateCycle (machine, operationSlot1, T (3), null);
          if (2 == step) {
            cycle.SetEstimatedEnd (T (5.5));
            CreateCycle (machine, operationSlot2, T (10), T (12));
          }
        },
        Create = create,
        Ranges = GetRanges (11, 3.5, 4, 5, 6, 7),
      };

    [Test]
    public void TestCycleEndOperationChange ([Values] bool operationKnown)
      => OperationChange (Creator<Lemoine.Plugin.DynamicTimesCycle.CycleEnd> (), operationKnown).Check ();

    [Test]
    public void TestCycleNextProductionEndOperationChange ([Values] bool operationKnown)
      => OperationChange (Creator<Lemoine.Plugin.CycleIsProduction.NextProductionEnd> ("{}"), operationKnown).Check ();

    /// <summary>
    /// The sequence ends at 6
    ///
    /// While its slot has no end, a detection date/time that would be the current date/time must not be considered
    /// </summary>
    [Test]
    public void TestSequenceEndActive ([Values] bool withEnd)
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = s_detectionExtensions,
        Steps = 2,
        SetUp = (machine, step) => {
          SetDetection (T ((step, withEnd) switch { (1, true) => 4.5, (1, false) => 9, _ => 30 }));
          var sequences = ModelDAOHelper.DAOFactory.SequenceDAO.FindAll ().OrderBy (s => s.Id).Take (2).ToList ();
          var ranges = (step, withEnd) switch {
            (1, true) => new[] { R (0, 5) },
            (1, false) => new[] { R (0) },
            _ => new[] { R (0, 6), R (6, 9) },
          };
          for (int i = 0; i < ranges.Length; ++i) {
            ModelDAOHelper.DAOFactory.SequenceSlotDAO.MakePersistent (ModelDAOHelper.ModelFactory
              .CreateSequenceSlot (machine.MainMachineModule, sequences[i], ranges[i]));
          }
        },
        Create = Creator<Lemoine.Plugin.DynamicTimesSequence.SequenceEnd> (),
        Ranges = GetRanges (10, 1, 2, 4, 4.75, 7),
        YesBeforeResult = withEnd,
      }.Check ();

    [Test]
    public void TestSequenceEnd ()
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = s_detectionExtensions,
        Steps = 3,
        SetUp = (machine, step) => {
          SetDetection (step switch { 1 => T (3), 2 => T (8), _ => T (30) });
          var sequences = ModelDAOHelper.DAOFactory.SequenceDAO.FindAll ().OrderBy (s => s.Id).Take (2).ToList ();
          Assert.That (sequences, Has.Count.EqualTo (2));
          var ranges = step switch {
            1 => new[] { R (0, 3) },
            2 => new[] { R (0, 6), R (6, 8) },
            _ => new[] { R (0, 6), R (6, 9) },
          };
          for (int i = 0; i < ranges.Length; ++i) {
            var sequenceSlot = ModelDAOHelper.ModelFactory
              .CreateSequenceSlot (machine.MainMachineModule, sequences[i], ranges[i]);
            ModelDAOHelper.DAOFactory.SequenceSlotDAO.MakePersistent (sequenceSlot);
          }
        },
        Create = Creator<Lemoine.Plugin.DynamicTimesSequence.SequenceEnd> (),
        Ranges = GetRanges (8, 1, 2, 4, 5, 7),
      }.Check ();
    #endregion // Cycles and sequences

    #region Redirections
    /// <summary>
    /// EventA at 8 and 15, known until 3, 9 then 40
    /// </summary>
    void SetEvents (int step)
    {
      var knownUntil = T (step switch { 1 => 3, 2 => 9, _ => 40 });
      EventADynamicTime.EventSource.Set (knownUntil, new[] { T (8), T (15) }.Where (x => x <= knownUntil).ToArray ());
    }

    /// <summary>
    /// The next event is the same, but the shift changes in between: the limit is not the same
    /// </summary>
    [Test]
    public void TestApplicableAtMachineStateShift ()
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = new[] { typeof (EventADynamicTime) },
        Steps = 3,
        SetUp = (machine, step) => {
          SetEvents (step);
          foreach (var slot in ModelDAOHelper.DAOFactory.ObservationStateSlotDAO.FindOverlapsRange (machine, R (0, 50))) {
            ModelDAOHelper.DAOFactory.ObservationStateSlotDAO.MakeTransient (slot);
          }
          ModelDAOHelper.DAOFactory.Flush ();
          AddObservationStateSlot (machine, R (0, 1.5), 1);
          AddObservationStateSlot (machine, R (1.5, 50), 2);
        },
        Create = Creator<Lemoine.Plugin.ApplicableAtMachineStateShift.ApplicableAtMachineStateShift> ("""{"Name": "Test", "RedirectName": "EventA"}"""),
        Ranges = GetRanges (12, 0.5, 1, 2, 2.5, 4, 9, 11),
      }.Check ();

    static void AddObservationStateSlot (IMachine machine, UtcDateTimeRange range, int shiftId)
    {
      var slot = ModelDAOHelper.ModelFactory.CreateObservationStateSlot (machine, range);
      slot.MachineObservationState = ModelDAOHelper.DAOFactory.MachineObservationStateDAO
        .FindById ((int)MachineObservationStateId.Attended);
      slot.Shift = ModelDAOHelper.DAOFactory.ShiftDAO.FindById (shiftId);
      ModelDAOHelper.DAOFactory.ObservationStateSlotDAO.MakePersistent (slot);
    }

    [Test]
    public void TestSwitchByDetectedCyclesProduction ()
      => new DynamicTimeEquivalenceChecker {
        ExtensionTypes = new[] { typeof (NoCycleNextProductionStart) },
        Steps = 3,
        SetUp = (machine, step) => SetEvents (step),
        Create = Creator<Lemoine.Plugin.SwitchByDetectedCyclesProduction.NextProductionStart> (
          """{"NamePrefix": "Test", "WithCyclesPrefix": "Cycle", "NoCyclePrefix": "NoCycle", "Period": "1.00:00:00"}"""),
        Ranges = GetRanges (12, 1, 2, 4, 9, 11),
      }.Check ();
    #endregion // Redirections
  }
}
