// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.UnitTests;
using NHibernate.Criterion;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// Unit tests for the analysis status Duplicate, that is set to a modification with a dynamic time
  /// when an equivalent modification is already being processed,
  /// and for the status DuplicatePending, when this is not known yet
  /// </summary>
  [TestFixture]
  [NonParallelizable] // Static events in NextEventExtension
  public class DuplicateModification_UnitTest : Lemoine.UnitTests.WithHourTimeStamp
  {
    static readonly ILog log = LogManager.GetLogger (typeof (DuplicateModification_UnitTest).FullName);

    /// <summary>
    /// Dynamic time that returns the first event after the requested date/time.
    /// The events are known until <see cref="KnownUntil"/>
    /// </summary>
    class NextEventExtension : IDynamicTimeExtension
    {
      public static IList<DateTime> Events { get; } = new List<DateTime> ();

      public static DateTime KnownUntil { get; set; }

      public IMachine Machine { get; private set; }

      public string Name => "NextEvent";

      public bool UniqueInstance => true;

      public bool Initialize (IMachine machine, string parameter)
      {
        this.Machine = machine;
        return true;
      }

      public bool IsApplicable () => true;

      public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime) => DynamicTimeApplicableStatus.Always;

      public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit)
      {
        var events = Events.Where (x => (dateTime < x) && (x <= KnownUntil));
        if (events.Any ()) {
          return this.CreateFinal (events.Min ());
        }
        return this.CreateWithHint (new UtcDateTimeRange (hint.Intersects (new UtcDateTimeRange (KnownUntil))));
      }

      public DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
        => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByHint (this, range1, range2);

      public TimeSpan GetCacheTimeout (IDynamicTimeResponse data) => TimeSpan.FromTicks (0);
    }

    public DuplicateModification_UnitTest ()
      : base (UtcDateTime.From (2018, 10, 01, 08, 00, 00))
    {
    }

    IMonitoredMachine m_machine;

    /// <summary>
    /// Run a test in a transaction that is rolled back, the events being known until T(4)
    /// </summary>
    void RunTest (Action test)
    {
      Lemoine.Plugin.ReasonDefaultManagement.ReasonDefaultManagement.Install ();
      Lemoine.Extensions.ExtensionManager.Add (typeof (NextEventExtension));
      Lemoine.Extensions.ExtensionManager.Add (typeof (AutoReasonCoffee));
      NextEventExtension.Events.Clear ();
      NextEventExtension.KnownUntil = T (4);
      try {
        Lemoine.Info.ConfigSet
          .ForceValue ("ReasonSlotDAO.FindProcessing.LowerLimit", TimeSpan.FromDays (20 * 365));
        using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
        using (var transaction = session.BeginTransaction ()) {
          m_machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (3);
          try {
            test ();
          }
          finally {
            transaction.Rollback ();
          }
        }
      }
      finally {
        Lemoine.Extensions.ExtensionManager.ClearAdditionalExtensions ();
        Lemoine.Info.ConfigSet.ResetForceValues ();
        NextEventExtension.Events.Clear ();
      }
    }

    /// <summary>
    /// Run several analysis passes
    ///
    /// Note: RunMakeAnalysis can't be used because the dynamic end trackers may remain pending
    /// </summary>
    void Analyze ()
    {
      ModelDAOHelper.DAOFactory.Flush ();
      AnalysisUnitTests.RunPasses (m_machine, 3);
      DAOFactory.EmptyAccumulators ();
      ModelDAOHelper.DAOFactory.Flush ();
    }

    static void CheckDuplicate (IMachineModification modification, IMachineModification running)
    {
      var logs = ModelDAOHelper.DAOFactory.MachineModificationLogDAO.FindAll ()
        .Where (x => ((Lemoine.Collections.IDataWithId<long>)x.Modification).Id == GetId (modification));
      Assert.Multiple (() => {
        Assert.That (running.AnalysisStatus, Is.EqualTo (AnalysisStatus.PendingSubModifications), "status of the running modification");
        Assert.That (modification.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate), "status of the duplicate");
        Assert.That (modification.AnalysisSubModifications, Is.False, "no sub-modification");
        Assert.That (modification.AnalysisCompletionOrder, Is.Not.Null, "completion order");
        Assert.That (logs.Any (x => x.Message.Contains (GetId (running).ToString ())), Is.True, "log with the id of the running modification");
      });
    }

    static void CheckNotDuplicate (IMachineModification modification)
    {
      Assert.That (modification.AnalysisStatus, Is.Not.EqualTo (AnalysisStatus.Duplicate)
        .And.Not.EqualTo (AnalysisStatus.DuplicatePending)
        .And.Not.EqualTo (AnalysisStatus.New));
    }

    /// <summary>
    /// Check the modification waits for another one, and that nothing was applied for it
    /// </summary>
    static void CheckWaiting (IMachineModification modification, IMachineModification other)
    {
      var logs = ModelDAOHelper.DAOFactory.MachineModificationLogDAO.FindAll ()
        .Where (x => ((Lemoine.Collections.IDataWithId<long>)x.Modification).Id == GetId (modification));
      Assert.Multiple (() => {
        Assert.That (modification.AnalysisStatus, Is.EqualTo (AnalysisStatus.DuplicatePending), "status");
        Assert.That (modification.AnalysisSubModifications, Is.False, "no sub-modification");
        Assert.That (modification.AnalysisCompletionOrder, Is.Null, "completion order");
        Assert.That (modification.StatusPriority, Is.LessThan (modification.Priority), "priority");
        Assert.That (ModelDAOHelper.DAOFactory.ModificationDAO.GetCompletion (modification), Is.EqualTo (1.0), "completion");
        Assert.That (logs.Count (), Is.EqualTo (1), "only one log, even after several passes");
        Assert.That (logs.All (x => x.Message.Contains (GetId (other).ToString ())), Is.True, "log with the id of the other modification");
      });
    }

    /// <summary>
    /// Set what happens while the modification that starts at T(5) waits for the one that starts at T(1)
    /// </summary>
    static void SetProgress (string progress)
    {
      switch (progress) {
      case "noEventUntil7": // Same dynamic end, still unknown
        NextEventExtension.KnownUntil = T7;
        break;
      case "eventAt6": // Same dynamic end, the first modification is completed
        NextEventExtension.Events.Add (T7.AddHours (-1));
        NextEventExtension.KnownUntil = T7;
        break;
      case "eventBefore5": // Different dynamic end, the first modification is completed, the second one is not known yet
        NextEventExtension.Events.Add (T7.AddHours (-2.5));
        NextEventExtension.KnownUntil = T7.AddHours (-2.25);
        break;
      default:
        throw new ArgumentException ("Unknown progress", nameof (progress));
      }
    }

    static DateTime T7 => UtcDateTime.From (2018, 10, 01, 15, 00, 00);

    static long GetId (IModification modification) => ((Lemoine.Collections.IDataWithId<long>)modification).Id;

    #region Status
    /// <summary>
    /// Duplicate must be considered the same way as Done
    /// </summary>
    [Test]
    public void TestStatusLikeDone ()
    {
      var duplicate = AnalysisStatus.Duplicate;
      var done = AnalysisStatus.Done;
      Assert.Multiple (() => {
        Assert.That (duplicate.IsCompletedSuccessfully (), Is.True);
        Assert.That (duplicate.IsCompletedSuccessfully (), Is.EqualTo (done.IsCompletedSuccessfully ()));
        Assert.That (duplicate.IsInProgress (), Is.EqualTo (done.IsInProgress ()));
        Assert.That (duplicate.IsNew (), Is.EqualTo (done.IsNew ()));
        Assert.That (duplicate.IsNotCompleted (), Is.EqualTo (done.IsNotCompleted ()));
        Assert.That (duplicate.IsWaitingOrNotCompleted (), Is.EqualTo (done.IsWaitingOrNotCompleted ()));
        Assert.That (duplicate.IsInError (), Is.EqualTo (done.IsInError ()));
        Assert.That (duplicate.GetDescription (), Is.Not.Empty);
      });
    }

    /// <summary>
    /// DuplicatePending must be considered the same way as Pending
    /// </summary>
    [Test]
    public void TestStatusLikePending ()
    {
      var waiting = AnalysisStatus.DuplicatePending;
      var pending = AnalysisStatus.Pending;
      Assert.Multiple (() => {
        Assert.That (waiting.IsWaiting (), Is.True);
        Assert.That (pending.IsWaiting (), Is.True);
        Assert.That (waiting.IsWaitingOrNotCompleted (), Is.True);
        Assert.That (waiting.IsCompletedSuccessfully (), Is.EqualTo (pending.IsCompletedSuccessfully ()));
        Assert.That (waiting.IsInProgress (), Is.EqualTo (pending.IsInProgress ()));
        Assert.That (waiting.IsNew (), Is.EqualTo (pending.IsNew ()));
        Assert.That (waiting.IsNotCompleted (), Is.EqualTo (pending.IsNotCompleted ()));
        Assert.That (waiting.IsInError (), Is.EqualTo (pending.IsInError ()));
        Assert.That (waiting.GetDescription (), Is.Not.Empty);
      });
    }
    #endregion // Status

    #region MachineStateTemplateAssociation
    static IMachineStateTemplate GetTemplate (StateTemplate stateTemplate)
      => ModelDAOHelper.DAOFactory.MachineStateTemplateDAO.FindById ((int)stateTemplate);

    /// <summary>
    /// Add an association with by default a next machine state template,
    /// because without it there is no dynamic end tracker and the association is completed at once
    /// </summary>
    IMachineStateTemplateAssociation AddTemplate (UtcDateTimeRange range, StateTemplate stateTemplate = StateTemplate.Attended,
      string dynamic = ",NextEvent", Action<IMachineStateTemplateAssociation> change = null)
    {
      var association = ModelDAOHelper.ModelFactory
        .CreateMachineStateTemplateAssociation (m_machine, GetTemplate (stateTemplate), range);
      association.Dynamic = dynamic;
      association.NextMachineStateTemplate = GetTemplate (StateTemplate.Unattended);
      association.DateTime = range.Lower.Value;
      association.Priority = 1000;
      change?.Invoke (association);
      return ModelDAOHelper.DAOFactory.MachineStateTemplateAssociationDAO.MakePersistent (association);
    }

    IMachineStateTemplate GetTemplateAt (DateTime at)
      => NHibernateHelper.GetCurrentSession ()
      .CreateCriteria<ObservationStateSlot> ()
      .Add (Restrictions.Eq ("Machine", m_machine))
      .List<ObservationStateSlot> ()
      .FirstOrDefault (x => x.DateTimeRange.ContainsElement (at))
      ?.MachineStateTemplate;

    /// <summary>
    /// The same modification twice, or a later start before the hint of the dynamic end
    /// </summary>
    [TestCase (1)]
    [TestCase (2)]
    public void TestTemplateDuplicate (int secondStart)
    {
      RunTest (() => {
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (secondStart));
        Analyze ();
        CheckDuplicate (second, first);

        // A third one: the previous duplicate must be ignored
        var third = AddTemplate (R (3));
        Analyze ();
        CheckDuplicate (third, first);
      });
    }

    /// <summary>
    /// Same dynamic start
    /// </summary>
    [Test]
    public void TestTemplateDuplicateDynamicStart ()
    {
      RunTest (() => {
        var first = AddTemplate (R (1), dynamic: "NextEvent,");
        Analyze ();
        Assert.That (first.AnalysisStatus, Is.EqualTo (AnalysisStatus.Pending));
        var second = AddTemplate (R (2), dynamic: "NextEvent,");
        Analyze ();
        Assert.Multiple (() => {
          Assert.That (first.AnalysisStatus, Is.EqualTo (AnalysisStatus.Pending));
          Assert.That (second.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));
        });
      });
    }

    /// <summary>
    /// The dynamic end comes from the machine state template
    /// </summary>
    [Test]
    public void TestTemplateDuplicateDynamicEndOfTemplate ()
    {
      RunTest (() => {
        GetTemplate (StateTemplate.Attended).DynamicEnd = "NextEvent";
        var first = AddTemplate (R (1), dynamic: null);
        Analyze ();
        var second = AddTemplate (R (2), dynamic: null);
        Analyze ();
        CheckDuplicate (second, first);
      });
    }

    /// <summary>
    /// The events are not known yet at the start of the second modification,
    /// so it is not known yet whether the dynamic end is the same: wait for it
    /// </summary>
    [TestCase ("noEventUntil7", true)]
    [TestCase ("eventAt6", true)]
    [TestCase ("eventBefore5", false)]
    public void TestTemplateWait (string progress, bool expectedDuplicate)
    {
      RunTest (() => {
        var attended = GetTemplate (StateTemplate.Attended);
        var unattended = GetTemplate (StateTemplate.Unattended);
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (5));
        Analyze ();
        CheckWaiting (second, first);

        SetProgress (progress);
        Analyze ();
        if (expectedDuplicate) {
          Assert.That (second.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));
          Assert.That (second.AnalysisSubModifications, Is.False);
        }
        else {
          CheckNotDuplicate (second);
        }
        Assert.Multiple (() => {
          Assert.That (first.AnalysisStatus,
            Is.EqualTo (progress.Equals ("noEventUntil7") ? AnalysisStatus.PendingSubModifications : AnalysisStatus.Done));
          Assert.That (GetTemplateAt (T (4)), Is.EqualTo (attended), "T(4)");
          Assert.That (GetTemplateAt (T (4.75)), Is.EqualTo (progress.Equals ("eventBefore5") ? unattended : attended), "T(4.75)");
          Assert.That (GetTemplateAt (T (5.5)), Is.EqualTo (attended), "T(5.5)");
          Assert.That (GetTemplateAt (T (10)), Is.EqualTo (progress.Equals ("eventAt6") ? unattended : attended), "T(10)");
        });
      });
    }

    /// <summary>
    /// A more recent modification that was applied during the wait must not be overwritten afterwards
    /// </summary>
    [Test]
    public void TestTemplateWaitNewerModification ()
    {
      RunTest (() => {
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (5));
        Analyze ();
        CheckWaiting (second, first);
        var newer = AddTemplate (R (7), StateTemplate.OnSite, dynamic: null);
        Analyze ();
        Assert.That (newer.AnalysisStatus.IsCompletedSuccessfully (), Is.True);

        SetProgress ("eventBefore5");
        Analyze ();
        CheckNotDuplicate (second);
        Assert.Multiple (() => {
          Assert.That (GetTemplateAt (T (4.75)), Is.EqualTo (GetTemplate (StateTemplate.Unattended)), "T(4.75)");
          Assert.That (GetTemplateAt (T (6)), Is.EqualTo (GetTemplate (StateTemplate.Attended)), "T(6)");
          Assert.That (GetTemplateAt (T (8)), Is.EqualTo (GetTemplate (StateTemplate.OnSite)), "T(8)");
        });
      });
    }

    /// <summary>
    /// A third modification may be the duplicate of the one that waits
    /// </summary>
    [Test]
    public void TestTemplateDuplicateOfWaiting ()
    {
      RunTest (() => {
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (5));
        Analyze ();
        var third = AddTemplate (R (5));
        Analyze ();
        CheckWaiting (second, first);
        Assert.That (third.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));

        SetProgress ("eventBefore5");
        Analyze ();
        CheckNotDuplicate (second);
        Assert.That (GetTemplateAt (T (6)), Is.EqualTo (GetTemplate (StateTemplate.Attended)));
      });
    }

    /// <summary>
    /// The detection is turned off during the wait: process the modification
    /// </summary>
    [Test]
    public void TestTemplateWaitNotActiveAnyMore ()
    {
      RunTest (() => {
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (5));
        Analyze ();
        CheckWaiting (second, first);
        Lemoine.Info.ConfigSet.ForceValue ("Analysis.DuplicateModification.Active", false);
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// The steps of the first call must not be skipped after the wait: the link operation is created
    /// </summary>
    [Test]
    public void TestTemplateWaitLinkOperation ()
    {
      RunTest (() => {
        GetTemplate (StateTemplate.Attended).LinkOperationDirection = LinkDirection.Left;
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (5));
        Analyze ();
        CheckWaiting (second, first);

        // Note: the first modification is not completed because of its own link operation that waits for some data
        Lemoine.Info.ConfigSet.ForceValue ("Analysis.DuplicateModification.Active", false);
        Analyze ();
        CheckNotDuplicate (second);
        Assert.That (second.SubModifications.OfType<ILinkOperation> ().Count (), Is.EqualTo (1));
      });
    }

    /// <summary>
    /// The second modification starts before the running one: it must be processed
    /// </summary>
    [Test]
    public void TestTemplateEarlierStart ()
    {
      RunTest (() => {
        AddTemplate (R (2));
        Analyze ();
        var second = AddTemplate (R (1));
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// The first modification is already completed
    /// </summary>
    [Test]
    public void TestTemplateFirstCompleted ()
    {
      RunTest (() => {
        NextEventExtension.Events.Add (T (3));
        var first = AddTemplate (R (1));
        Analyze ();
        Assert.That (first.AnalysisStatus, Is.EqualTo (AnalysisStatus.Done));
        var second = AddTemplate (R (2));
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// One parameter is different
    /// </summary>
    [TestCase ("template")]
    [TestCase ("end")]
    [TestCase ("dynamic")]
    [TestCase ("force")]
    [TestCase ("option")]
    [TestCase ("next")]
    [TestCase ("user")]
    public void TestTemplateDifferentParameter (string parameter)
    {
      RunTest (() => {
        AddTemplate (R (1));
        Analyze ();
        var range = parameter.Equals ("end") ? R (2, 20) : R (2);
        var template = parameter.Equals ("template") ? StateTemplate.OnSite : StateTemplate.Attended;
        var dynamic = parameter.Equals ("dynamic") ? null : ",NextEvent";
        var second = AddTemplate (range, template, dynamic, x => {
          switch (parameter) {
          case "force":
            x.Force = true;
            break;
          case "option":
            x.Option = AssociationOption.ProgressiveStrategy;
            break;
          case "next":
            x.NextMachineStateTemplate = GetTemplate (StateTemplate.OnSite);
            break;
          case "user":
            x.User = ModelDAOHelper.DAOFactory.UserDAO.FindById (1);
            break;
          }
        });
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// Another machine state template was set in the mean time: the second modification must restore the first one
    /// </summary>
    [Test]
    public void TestTemplateOverwrittenInBetween ()
    {
      RunTest (() => {
        AddTemplate (R (1));
        Analyze ();
        AddTemplate (R (2), StateTemplate.Unattended, dynamic: null);
        Analyze ();
        var third = AddTemplate (R (3));
        Analyze ();
        CheckNotDuplicate (third);
        Assert.That (GetTemplateAt (T (3)), Is.EqualTo (GetTemplate (StateTemplate.Attended)));
      });
    }

    /// <summary>
    /// The detection is not active
    /// </summary>
    [Test]
    public void TestTemplateNotActive ()
    {
      RunTest (() => {
        Lemoine.Info.ConfigSet.ForceValue ("Analysis.DuplicateModification.Active", false);
        AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (2));
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// The duplicate must not restrict the running modification:
    /// the next machine state template is applied from the dynamic end and it is not interrupted
    /// </summary>
    [Test]
    public void TestTemplateDuplicateDoesNotRestrict ()
    {
      RunTest (() => {
        var attended = GetTemplate (StateTemplate.Attended);
        var unattended = GetTemplate (StateTemplate.Unattended);
        var first = AddTemplate (R (1));
        Analyze ();
        var second = AddTemplate (R (3));
        Analyze ();
        CheckDuplicate (second, first);

        NextEventExtension.Events.Add (T (6));
        NextEventExtension.KnownUntil = T (7);
        Analyze ();
        Assert.Multiple (() => {
          Assert.That (first.AnalysisStatus, Is.EqualTo (AnalysisStatus.Done));
          Assert.That (second.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));
          Assert.That (GetTemplateAt (T (2)), Is.EqualTo (attended), "T(2)");
          Assert.That (GetTemplateAt (T (5)), Is.EqualTo (attended), "T(5)");
          Assert.That (GetTemplateAt (T (6.5)), Is.EqualTo (unattended), "T(6.5)");
          Assert.That (GetTemplateAt (T (10)), Is.EqualTo (unattended), "T(10)");
        });
      });
    }

    /// <summary>
    /// The two modifications are created before the analysis
    /// </summary>
    [Test]
    public void TestTemplateBothNew ()
    {
      RunTest (() => {
        var attended = GetTemplate (StateTemplate.Attended);
        var first = AddTemplate (R (1));
        var second = AddTemplate (R (2));
        Analyze ();
        CheckDuplicate (second, first);
        Assert.Multiple (() => {
          Assert.That (GetTemplateAt (T (1.5)), Is.EqualTo (attended), "T(1.5)");
          Assert.That (GetTemplateAt (T (3)), Is.EqualTo (attended), "T(3)");
          Assert.That (GetTemplateAt (T (10)), Is.EqualTo (attended), "T(10)");
        });
      });
    }
    #endregion // MachineStateTemplateAssociation

    #region ReasonMachineAssociation
    /// <summary>
    /// Create the data that is required by the reasons: one inactive reason slot T(0)-T(4)
    /// </summary>
    void CreateReasonData ()
    {
      var daoFactory = ModelDAOHelper.DAOFactory;
      var attended = daoFactory.MachineObservationStateDAO.FindById ((int)MachineObservationStateId.Attended);
      var unanswered = daoFactory.ReasonDAO.FindById (4);
      var inactive = daoFactory.MachineModeDAO.FindById (1);
      IReasonSlot slot = new ReasonSlot (m_machine, R (0, 4));
      slot.MachineMode = inactive;
      slot.MachineObservationState = attended;
      ((ReasonSlot)slot).SetDefaultReason (unanswered, 10.0, true, false);
      daoFactory.ReasonSlotDAO.MakePersistent (slot);
      IMachineStatus machineStatus = new MachineStatus (m_machine);
      machineStatus.CncMachineMode = inactive;
      machineStatus.MachineMode = inactive;
      machineStatus.MachineObservationState = attended;
      machineStatus.Reason = unanswered;
      machineStatus.ReasonSlotEnd = T (4);
      daoFactory.MachineStatusDAO.MakePersistent (machineStatus);
    }

    IReasonMachineAssociation AddReason (UtcDateTimeRange range, bool manual = false, int reasonId = 28, double score = 100.0,
      string dynamic = ",NextEvent", string details = "", string jsonData = null, AssociationOption? option = null)
    {
      var reason = ModelDAOHelper.DAOFactory.ReasonDAO.FindById (reasonId);
      var association = ModelDAOHelper.ModelFactory.CreateReasonMachineAssociation (m_machine, range);
      if (manual) {
        association.SetManualReason (reason, score, details, jsonData);
      }
      else {
        association.SetAutoReason (reason, score, false, details, jsonData);
      }
      association.Dynamic = dynamic;
      association.Option = option;
      association.DateTime = range.Lower.Value;
      association.Priority = 1000;
      return new ReasonMachineAssociationDAO ().MakePersistent (association);
    }

    /// <summary>
    /// The same modification twice, or a later start before the hint of the dynamic end:
    /// only one reason proposal must be created
    /// </summary>
    [TestCase (1)]
    [TestCase (2)]
    public void TestReasonDuplicate (int secondStart)
    {
      RunTest (() => {
        CreateReasonData ();
        var first = AddReason (R (1));
        Analyze ();
        var second = AddReason (R (secondStart));
        Analyze ();
        CheckDuplicate (second, first);
        Assert.Multiple (() => {
          Assert.That (ModelDAOHelper.DAOFactory.ReasonProposalDAO.Get (first)?.DateTimeRange.Lower.Value, Is.EqualTo (T (1)));
          Assert.That (ModelDAOHelper.DAOFactory.ReasonProposalDAO.Get (second), Is.Null);
        });
      });
    }

    /// <summary>
    /// The manual reasons are always processed, whichever their dynamic end is
    /// </summary>
    [TestCase (1)]
    [TestCase (2)]
    [TestCase (5)]
    public void TestReasonManualNeverDuplicate (int secondStart)
    {
      RunTest (() => {
        CreateReasonData ();
        AddReason (R (1), manual: true);
        Analyze ();
        var second = AddReason (R (secondStart), manual: true);
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// It is not known yet whether the dynamic end is the same: wait for it
    /// and create a second reason proposal only if it is different
    /// </summary>
    [TestCase ("noEventUntil7", true)]
    [TestCase ("eventAt6", true)]
    [TestCase ("eventBefore5", false)]
    public void TestReasonWait (string progress, bool expectedDuplicate)
    {
      RunTest (() => {
        CreateReasonData ();
        var first = AddReason (R (1));
        Analyze ();
        var second = AddReason (R (5));
        Analyze ();
        CheckWaiting (second, first);
        Assert.That (ModelDAOHelper.DAOFactory.ReasonProposalDAO.Get (second), Is.Null);

        ModelDAOHelper.DAOFactory.MachineStatusDAO.FindById (m_machine.Id).ReasonSlotEnd = T (6.5);
        SetProgress (progress);
        Analyze ();
        if (expectedDuplicate) {
          Assert.That (second.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));
        }
        else {
          CheckNotDuplicate (second);
        }
        Assert.Multiple (() => {
          Assert.That (ModelDAOHelper.DAOFactory.ReasonProposalDAO.Get (first)?.DateTimeRange.Lower.Value, Is.EqualTo (T (1)));
          Assert.That (ModelDAOHelper.DAOFactory.ReasonProposalDAO.Get (second), expectedDuplicate ? Is.Null : Is.Not.Null);
        });
      });
    }

    /// <summary>
    /// Progressive strategy
    /// </summary>
    [Test]
    public void TestReasonDuplicateProgressive ()
    {
      RunTest (() => {
        CreateReasonData ();
        var first = AddReason (R (1), option: AssociationOption.ProgressiveStrategy);
        Analyze ();
        Assert.That (first.AnalysisStatus.IsWaitingOrNotCompleted (), Is.True);
        var second = AddReason (R (2), option: AssociationOption.ProgressiveStrategy);
        Analyze ();
        Assert.That (second.AnalysisStatus, Is.EqualTo (AnalysisStatus.Duplicate));
      });
    }

    /// <summary>
    /// The second modification is not equivalent
    /// </summary>
    [TestCase ("eventInBetween")]
    [TestCase ("earlierStart")]
    [TestCase ("reason")]
    [TestCase ("kind")]
    [TestCase ("score")]
    [TestCase ("details")]
    [TestCase ("jsonData")]
    [TestCase ("option")]
    [TestCase ("end")]
    [TestCase ("notActive")]
    public void TestReasonNotDuplicate (string difference)
    {
      RunTest (() => {
        CreateReasonData ();
        AddReason (R (2));
        Analyze ();

        IReasonMachineAssociation second;
        switch (difference) {
        case "eventInBetween":
          NextEventExtension.Events.Add (T (2.5));
          second = AddReason (R (3));
          break;
        case "earlierStart":
          second = AddReason (R (1));
          break;
        case "reason":
          second = AddReason (R (3), reasonId: 4);
          break;
        case "kind":
          second = AddReason (R (3), manual: true);
          break;
        case "score":
          second = AddReason (R (3), score: 90.0);
          break;
        case "details":
          second = AddReason (R (3), details: "details");
          break;
        case "jsonData":
          second = AddReason (R (3), jsonData: """{"a":1}""");
          break;
        case "option":
          second = AddReason (R (3), option: AssociationOption.ProgressiveStrategy);
          break;
        case "end":
          second = AddReason (R (3, 20));
          break;
        case "notActive":
          Lemoine.Info.ConfigSet.ForceValue ("Analysis.DuplicateModification.Active", false);
          second = AddReason (R (3));
          break;
        default:
          throw new ArgumentException ("Unknown test case", nameof (difference));
        }
        Analyze ();
        CheckNotDuplicate (second);
      });
    }

    /// <summary>
    /// Another reason with the same score was set in the mean time: the third modification must restore the first one
    /// </summary>
    [Test]
    public void TestReasonOverwrittenInBetween ()
    {
      RunTest (() => {
        CreateReasonData ();
        AddReason (R (1));
        Analyze ();
        AddReason (R (2, 3), reasonId: 4, dynamic: null);
        Analyze ();
        var third = AddReason (R (2));
        Analyze ();
        CheckNotDuplicate (third);
      });
    }

    /// <summary>
    /// Without any dynamic time, a modification is never a duplicate
    /// </summary>
    [Test]
    public void TestReasonNoDynamicTime ()
    {
      RunTest (() => {
        CreateReasonData ();
        AddReason (R (1), manual: true, dynamic: null, option: AssociationOption.TrackSlotChanges);
        Analyze ();
        var second = AddReason (R (1), manual: true, dynamic: null, option: AssociationOption.TrackSlotChanges);
        Analyze ();
        CheckNotDuplicate (second);
      });
    }
    #endregion // ReasonMachineAssociation
  }
}
