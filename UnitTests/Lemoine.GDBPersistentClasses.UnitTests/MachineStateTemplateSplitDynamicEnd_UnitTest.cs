// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.Plugin.SameMachineMode;
using Lemoine.UnitTests;
using NHibernate.Criterion;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// Unit tests for the machine state template associations with a dynamic end
  /// that are split because the machine state template is already effective on a part of their range.
  ///
  /// The dynamic end of each part must be the one of the association that was split.
  /// The real dynamic time NextMachineMode is used
  /// </summary>
  [TestFixture]
  [NonParallelizable] // Static property in NotApplicableExtension
  public class MachineStateTemplateSplitDynamicEnd_UnitTest : WithHourTimeStamp
  {
    static readonly ILog log = LogManager.GetLogger (typeof (MachineStateTemplateSplitDynamicEnd_UnitTest).FullName);

    /// <summary>
    /// Dynamic time that is not known yet, then not applicable
    /// </summary>
    class NotApplicableExtension : IDynamicTimeExtension
    {
      public static bool NotApplicable { get; set; }

      public IMachine Machine { get; private set; }

      public string Name => "NotApplicable";

      public bool UniqueInstance => true;

      public bool Initialize (IMachine machine, string parameter)
      {
        this.Machine = machine;
        return true;
      }

      public bool IsApplicable () => true;

      public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime) => DynamicTimeApplicableStatus.Always;

      public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit)
        => NotApplicable ? this.CreateNotApplicable () : this.CreateWithHint (hint);

      public DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
        => DynamicTimeEquivalence.Pending;

      public TimeSpan GetCacheTimeout (IDynamicTimeResponse data) => TimeSpan.FromTicks (0);
    }

    IMonitoredMachine m_machine;
    IMachineStateTemplate m_attended;
    IMachineStateTemplate m_unattended;

    public MachineStateTemplateSplitDynamicEnd_UnitTest ()
      : base (UtcDateTime.From (2018, 10, 01, 00, 00, 00))
    {
    }

    /// <summary>
    /// Run a test in a transaction that is rolled back
    ///
    /// The machine is unattended from T(0)
    /// </summary>
    void RunTest (Action test)
    {
      Lemoine.Extensions.ExtensionManager.Add (typeof (NextMachineMode));
      Lemoine.Extensions.ExtensionManager.Add (typeof (NotApplicableExtension));
      NotApplicableExtension.NotApplicable = false;
      try {
        using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
        using (var transaction = session.BeginTransaction ()) {
          try {
            Load ();
            AddTemplate (R (0), m_unattended, null);
            Analyze ();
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
        NotApplicableExtension.NotApplicable = false;
      }
    }

    void Load ()
    {
      m_machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (3);
      m_attended = ModelDAOHelper.DAOFactory.MachineStateTemplateDAO.FindById ((int)StateTemplate.Attended);
      m_unattended = ModelDAOHelper.DAOFactory.MachineStateTemplateDAO.FindById ((int)StateTemplate.Unattended);
    }

    /// <summary>
    /// Run several analysis passes
    ///
    /// The session is cleared before each pass, because the analysis service
    /// does not process the sub-modifications in the session that created them
    /// </summary>
    void Analyze ()
    {
      for (int i = 0; i < 4; ++i) {
        ModelDAOHelper.DAOFactory.Flush ();
        DAOFactory.EmptyAccumulators ();
        ModelDAOHelper.DAOFactory.Flush ();
        NHibernateHelper.GetCurrentSession ().Clear ();
        Load ();
        AnalysisUnitTests.RunPasses (m_machine, 1);
      }
      DAOFactory.EmptyAccumulators ();
      ModelDAOHelper.DAOFactory.Flush ();
    }

    void AddFact (UtcDateTimeRange range, MachineModeId machineModeId)
    {
      var machineMode = ModelDAOHelper.DAOFactory.MachineModeDAO.FindById ((int)machineModeId);
      var fact = ModelDAOHelper.ModelFactory
        .CreateFact (m_machine, range.Lower.Value, range.Upper.Value, machineMode);
      ModelDAOHelper.DAOFactory.FactDAO.MakePersistent (fact);
      ModelDAOHelper.DAOFactory.Flush ();
    }

    /// <summary>
    /// Add an association and return its id
    /// </summary>
    long AddTemplate (UtcDateTimeRange range, IMachineStateTemplate machineStateTemplate, string dynamic = ",NextMachineMode",
      AssociationOption? option = null)
    {
      var association = ModelDAOHelper.ModelFactory
        .CreateMachineStateTemplateAssociation (m_machine, machineStateTemplate, range);
      association.Dynamic = dynamic;
      if (!string.IsNullOrEmpty (dynamic)) {
        association.NextMachineStateTemplate = m_unattended;
      }
      association.Option = option;
      association.DateTime = range.Lower.Value;
      association.Priority = 1000;
      ModelDAOHelper.DAOFactory.MachineStateTemplateAssociationDAO.MakePersistent (association);
      return association.Id;
    }

    AnalysisStatus GetStatus (long id)
      => ModelDAOHelper.DAOFactory.MachineStateTemplateAssociationDAO.FindById (id, m_machine).AnalysisStatus;

    static int CountNotApplicable ()
      => NHibernateHelper.GetCurrentSession ()
      .CreateCriteria<MachineStateTemplateAssociation> ()
      .Add (Restrictions.Eq ("AnalysisStatus", AnalysisStatus.NotApplicable))
      .List<MachineStateTemplateAssociation> ()
      .Count;

    /// <summary>
    /// Check the machine state template (A for attended, U for unattended) at T(x+0.5) from x=0
    /// </summary>
    void CheckTemplates (string expected)
    {
      NHibernateHelper.GetCurrentSession ().Clear ();
      Load ();
      var slots = NHibernateHelper.GetCurrentSession ()
        .CreateCriteria<ObservationStateSlot> ()
        .Add (Restrictions.Eq ("Machine", m_machine))
        .List<ObservationStateSlot> ();
      var templates = Enumerable.Range (0, expected.Length)
        .Select (x => slots.Single (s => s.DateTimeRange.ContainsElement (T (x + 0.5))).MachineStateTemplate?.Id)
        .Select (id => (id == m_attended.Id) ? 'A' : ((id == m_unattended.Id) ? 'U' : '?'));
      Assert.That (new string (templates.ToArray ()), Is.EqualTo (expected));
    }

    /// <summary>
    /// The same association starts earlier than the running one, the dynamic end not being known yet
    /// </summary>
    [Test]
    public void TestEarlierStartPendingThenKnown ()
    {
      RunTest (() => {
        AddFact (R (0, 6), MachineModeId.Active);
        AddTemplate (R (4), m_attended);
        Analyze ();
        CheckTemplates ("UUUUAAAAAA");

        var second = AddTemplate (R (2), m_attended);
        Analyze ();
        CheckTemplates ("UUAAAAAAAA");
        Assert.That (CountNotApplicable (), Is.Zero);

        // The machine mode changes at T(7)
        AddFact (R (6, 7), MachineModeId.Active);
        AddFact (R (7, 8), MachineModeId.Inactive);
        Analyze ();
        CheckTemplates ("UUAAAAAUUU");
        Assert.That (GetStatus (second), Is.EqualTo (AnalysisStatus.Done));
      });
    }

    /// <summary>
    /// The machine state template that is already effective comes from an association without any dynamic time
    /// </summary>
    [Test]
    public void TestAlreadyEffectiveWithoutDynamicTime ()
    {
      RunTest (() => {
        AddFact (R (0, 6), MachineModeId.Active);
        AddTemplate (R (4), m_attended, null);
        Analyze ();
        AddTemplate (R (2), m_attended);
        Analyze ();
        CheckTemplates ("UUAAAAAAAA");
      });
    }

    /// <summary>
    /// Two parts, before and after a period [T(4), T(5)) that is already attended
    /// </summary>
    [Test]
    public void TestTwoParts ()
    {
      RunTest (() => {
        AddFact (R (0, 6), MachineModeId.Active);
        AddTemplate (R (4, 5), m_attended, null);
        Analyze ();
        AddTemplate (R (2), m_attended);
        Analyze ();
        CheckTemplates ("UUAAAAAAAA");
        Assert.That (CountNotApplicable (), Is.Zero);
      });
    }

    /// <summary>
    /// The machine mode changes between the creation of the parts and their analysis:
    /// the parts are applied until the dynamic end from the start of the association that was split,
    /// even if the dynamic end is before the start of the second part
    /// </summary>
    /// <param name="end">dynamic end, from which the dynamic end tracker applies the next machine state template</param>
    /// <param name="expected"></param>
    [TestCase (3, "UUAUUUUUUU")]
    [TestCase (6, "UUAAAAUUUU")]
    [TestCase (5, "UUAAAUUUUU")]
    public void TestDynamicEndKnownAfterSplit (double end, string expected)
    {
      RunTest (() => {
        AddFact (R (0, 2.5), MachineModeId.Active);
        AddTemplate (R (4, 5), m_attended, null);
        Analyze ();
        AddTemplate (R (2), m_attended);
        ModelDAOHelper.DAOFactory.Flush ();
        CreateParts ();

        AddFact (R (2.5, end), MachineModeId.Active);
        AddFact (R (end, 9), MachineModeId.Inactive);
        Analyze ();
        CheckTemplates (expected);
      });
    }

    /// <summary>
    /// Process the new association, then its sub-modification that is split, but not the parts
    /// </summary>
    void CreateParts ()
    {
      var association = (MachineStateTemplateAssociation)ModelDAOHelper.DAOFactory.MachineModificationDAO
        .GetFirstPendingModification (m_machine);
      while (AnalysisStatus.PendingSubModifications != association.AnalysisStatus) {
        association.MakeAnalysis ();
      }
      var aggressive = association.SubModifications.OfType<MachineStateTemplateAssociation> ()
        .Single (x => x.Dynamic.StartsWith ("?"));
      aggressive.MakeAnalysis ();
      // Note: the dynamic end tracker is a sub-modification too
      Assert.That (aggressive.SubModifications.OfType<MachineStateTemplateAssociation> ().Count (x => x.Dynamic.StartsWith ("?")), Is.EqualTo (2), "number of parts");
      ModelDAOHelper.DAOFactory.Flush ();
    }

    /// <summary>
    /// Like in the analysis service, each part is loaded in a session that is closed before the analysis:
    /// the association that was split is only a NHibernate proxy of this closed session
    /// </summary>
    [Test]
    public void TestPartLoadedAlone ()
    {
      RunTest (() => {
        AddFact (R (0, 6), MachineModeId.Active);
        AddTemplate (R (4, 5), m_attended, null);
        Analyze ();
        AddTemplate (R (2), m_attended);
        ModelDAOHelper.DAOFactory.Flush ();
        CreateParts ();
        var partIds = NHibernateHelper.GetCurrentSession ()
          .CreateCriteria<MachineStateTemplateAssociation> ()
          .List<MachineStateTemplateAssociation> ()
          .Where (x => (x.Dynamic ?? "").StartsWith ("?") && AnalysisStatus.New == x.AnalysisStatus)
          .Select (x => x.Id)
          .ToList ();
        Assert.That (partIds, Has.Count.EqualTo (2));

        foreach (var partId in partIds) {
          var part = LoadFromClosedSession (partId);
          part.MakeAnalysis ();
          DAOFactory.EmptyAccumulators ();
          ModelDAOHelper.DAOFactory.Flush ();
          Assert.That (part.AnalysisStatus, Is.Not.EqualTo (AnalysisStatus.NotApplicable));
        }
        CheckTemplates ("UUAAAAAAAA");
      });
    }

    /// <summary>
    /// Load an association the same way as a sub-modification in the analysis service
    /// </summary>
    MachineStateTemplateAssociation LoadFromClosedSession (long id)
    {
      var session = NHibernateHelper.GetCurrentSession ();
      session.Clear ();
      Load ();
      MachineStateTemplateAssociation association;
      using (var otherSession = session.SessionFactory.WithOptions ().Connection (session.Connection).OpenSession ()) {
        association = otherSession.CreateCriteria<MachineStateTemplateAssociation> ()
          .Add (Restrictions.Eq ("Id", id))
          .UniqueResult<MachineStateTemplateAssociation> ();
        association.Unproxy ();
      }
      Assert.That (NHibernate.NHibernateUtil.IsInitialized (association.ParentMachine), Is.False, "the test must start with a proxy");
      ModelDAOHelper.DAOFactory.ModificationDAO.Lock (association);
      return association;
    }

    /// <summary>
    /// A later equivalent association is not processed yet (potential duplicate)
    /// when the dynamic end tracker of the running one is processed: it must not restrict the next machine state template
    /// </summary>
    [Test]
    public void TestTrackerLoadedAloneWithPotentialDuplicate ()
    {
      RunTest (() => {
        AddFact (R (0, 6), MachineModeId.Active);
        AddTemplate (R (2), m_attended);
        Analyze ();
        AddTemplate (R (3), m_attended);
        AddFact (R (6, 9), MachineModeId.Inactive);
        ModelDAOHelper.DAOFactory.Flush ();
        var trackerId = NHibernateHelper.GetCurrentSession ()
          .CreateCriteria<MachineStateTemplateAssociation> ()
          .List<MachineStateTemplateAssociation> ()
          .Single (x => "NextMachineMode,".Equals (x.Dynamic)).Id;

        var tracker = LoadFromClosedSession (trackerId);
        tracker.MakeAnalysis ();
        ModelDAOHelper.DAOFactory.Flush ();
        Assert.Multiple (() => {
          Assert.That (tracker.AnalysisStatus, Is.EqualTo (AnalysisStatus.PendingSubModifications));
          Assert.That (tracker.SubModifications.Count (), Is.EqualTo (1), "next machine state template");
        });
      });
    }

    /// <summary>
    /// With the option DynamicEndBeforeRealEnd, the machine state template is cancelled
    /// if the dynamic end is after the end of the association,
    /// also when the dynamic end tracker is loaded like in the analysis service
    /// </summary>
    [Test]
    public void TestTrackerLoadedAloneCancel ()
    {
      RunTest (() => {
        AddFact (R (0, 3), MachineModeId.Active);
        AddTemplate (R (2, 5), m_attended, option: AssociationOption.DynamicEndBeforeRealEnd);
        Analyze ();
        CheckTemplates ("UUAAAUUU");
        AddFact (R (3, 8), MachineModeId.Active);
        var trackerId = NHibernateHelper.GetCurrentSession ()
          .CreateCriteria<MachineStateTemplateAssociation> ()
          .List<MachineStateTemplateAssociation> ()
          .Single (x => "NextMachineMode,".Equals (x.Dynamic)).Id;

        var tracker = LoadFromClosedSession (trackerId);
        tracker.MakeAnalysis ();
        Assert.That (tracker.AnalysisStatus, Is.EqualTo (AnalysisStatus.PendingSubModifications));
        Analyze ();
        CheckTemplates ("UUUUUUUU");
      });
    }

    /// <summary>
    /// Bounded association: the end is after the already effective period
    /// </summary>
    [TestCase (null)]
    [TestCase (AssociationOption.DynamicEndBeforeRealEnd)]
    public void TestBounded (AssociationOption? option)
    {
      RunTest (() => {
        AddFact (R (0, 2.5), MachineModeId.Active);
        AddTemplate (R (4, 5), m_attended, null);
        Analyze ();
        AddTemplate (R (2, 9), m_attended, option: option);
        ModelDAOHelper.DAOFactory.Flush ();
        CreateParts ();

        // The dynamic end T(6) is after the first part, but before the end of the association
        AddFact (R (2.5, 6), MachineModeId.Active);
        AddFact (R (6, 10), MachineModeId.Inactive);
        Analyze ();
        CheckTemplates ("UUAAAAUUUU");
        Assert.That (CountNotApplicable (), Is.Zero);
      });
    }

    /// <summary>
    /// A dynamic end that is really not applicable is still managed the same way: the parts are not applied
    /// </summary>
    [Test]
    public void TestNotApplicable ()
    {
      RunTest (() => {
        AddTemplate (R (4, 5), m_attended, null);
        Analyze ();
        AddTemplate (R (2), m_attended, ",NotApplicable");
        ModelDAOHelper.DAOFactory.Flush ();
        CreateParts ();

        NotApplicableExtension.NotApplicable = true;
        Analyze ();
        CheckTemplates ("UUUUAUUUUU");
        Assert.That (CountNotApplicable (), Is.GreaterThanOrEqualTo (2));
      });
    }
  }
}
