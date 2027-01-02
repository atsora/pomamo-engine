// Copyright (C) 2009-2023 Lemoine Automation Technologies
// Copyright (C) 2024 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.Core.Log;
using NHibernate;
using System.Collections.Generic;
using NHibernate.Criterion;
using System.Diagnostics;
using Lemoine.Collections;
using Lemoine.Core.ExceptionManagement;

namespace Lemoine.GDBPersistentClasses
{
  /// <summary>
  /// Implementation of <see cref="Lemoine.ModelDAO.IReasonSlotDAO">IReasonMachineAssociationDAO</see>
  /// </summary>
  public sealed class ReasonMachineAssociationDAO
    // TODO: change SaveOnly...
    : SaveOnlyByMachineNHibernateDAO<ReasonMachineAssociation, IReasonMachineAssociation, long>
    , IReasonMachineAssociationDAO
  {
    static readonly string MAX_MANUAL_REASON_DURATION_KEY = "Reason.Manual.MaxDuration";
    static readonly TimeSpan MAX_MANUAL_REASON_DURATION_DEFAULT = TimeSpan.FromHours (12);

    static readonly string MAX_AUTO_REASON_DURATION_KEY = "Reason.Auto.MaxDuration";
    static readonly TimeSpan MAX_AUTO_REASON_DURATION_DEFAULT = TimeSpan.FromDays (3);

    static readonly string MANUAL_REASON_PRIORITY_KEY = "Reason.Manual.Priority";
    static readonly int MANUAL_REASON_PRIORITY_DEFAULT = 1000;

    static readonly string AUTO_REASON_PRIORITY_KEY = "Reason.Auto.Priority";
    static readonly int AUTO_REASON_PRIORITY_DEFAULT = 80;

    static readonly ILog log = LogManager.GetLogger (typeof (ReasonMachineAssociationDAO).FullName);

    /// <summary>
    /// Insert a new row in database with a new manual reason
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="range"></param>
    /// <param name="reason"></param>
    /// <param name="reasonScore"></param>
    /// <param name="details"></param>
    /// <returns></returns>
    public long InsertManualReason (IMachine machine, UtcDateTimeRange range, IReason reason, double reasonScore, string details, string jsonData)
    {
      var association = ModelDAOHelper.ModelFactory.CreateReasonMachineAssociation (machine, range);
      association.SetManualReason (reason, reasonScore, details, jsonData);
      association.Option = AssociationOption.TrackSlotChanges;
      association.Priority = Lemoine.Info.ConfigSet
        .LoadAndGet (MANUAL_REASON_PRIORITY_KEY, MANUAL_REASON_PRIORITY_DEFAULT);
      return Insert (association);
    }

    /// <summary>
    /// Insert a new row in database to reset a reason
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="range"></param>
    /// <returns></returns>
    public long InsertResetReason (IMachine machine, UtcDateTimeRange range)
    {
      var association = ModelDAOHelper.ModelFactory.CreateReasonMachineAssociation (machine, range);
      association.ResetManualReason ();
      association.Priority = Lemoine.Info.ConfigSet
        .LoadAndGet (MANUAL_REASON_PRIORITY_KEY, MANUAL_REASON_PRIORITY_DEFAULT);
      return Insert (association);
    }

    /// <summary>
    /// Insert a new row in database with an auto-reason
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="range"></param>
    /// <param name="reason"></param>
    /// <param name="reasonScore"></param>
    /// <param name="details"></param>
    /// <param name="dynamic"></param>
    /// <param name="overwriteRequired"></param>
    /// <param name="option"></param>
    /// <returns></returns>
    public long InsertAutoReason (IMachine machine, UtcDateTimeRange range, IReason reason, double reasonScore, string details, string dynamic, bool overwriteRequired, AssociationOption? option, string jsonData = null)
    {
      var association = ModelDAOHelper.ModelFactory.CreateReasonMachineAssociation (machine, range);
      association.SetAutoReason (reason, reasonScore, overwriteRequired, details, jsonData);
      association.Dynamic = dynamic;
      association.Option = option;
      association.Priority = Lemoine.Info.ConfigSet
        .LoadAndGet (AUTO_REASON_PRIORITY_KEY, AUTO_REASON_PRIORITY_DEFAULT);
      return Insert (association);
    }

    /// <summary>
    /// <see cref="IReasonMachineAssociationDAO"/>
    /// </summary>
    /// <param name="reasonProposal"></param>
    /// <param name="end"></param>
    /// <param name="message"></param>
    /// <returns></returns>
    public IList<string> StopOrphanReasonProposal (IReasonProposal reasonProposal, DateTime end, string message)
    {
      if (reasonProposal is null) {
        log.Fatal ("StopOrphanReasonProposal: null reason proposal");
        throw new ArgumentNullException (nameof (reasonProposal));
      }
      if (!reasonProposal.Kind.IsAuto ()) {
        log.Error ($"StopOrphanReasonProposal: reason proposal id={reasonProposal.Id} is not an auto reason proposal, kind={reasonProposal.Kind}");
        throw new InvalidOperationException ($"Reason proposal {reasonProposal.Id} is not an auto reason proposal");
      }

      var actions = new List<string> ();
      var proposalRange = reasonProposal.DateTimeRange;
      if (Bound.Compare<DateTime> (proposalRange.Upper, end) <= 0) {
        actions.Add ($"reason proposal {reasonProposal.Id} {proposalRange} already ends before {end:o}: kept");
        return actions;
      }

      var machine = reasonProposal.Machine;
      var reason = reasonProposal.Reason;
      var reasonScore = reasonProposal.ReasonScore;
      var details = reasonProposal.ReasonDetails;
      var modificationId = reasonProposal.ModificationId;

      var newRange = new UtcDateTimeRange (proposalRange
        .Intersects (new UtcDateTimeRange (new LowerBound<DateTime> (null), end)));
      if (newRange.IsEmpty ()) {
        ModelDAOHelper.DAOFactory.ReasonProposalDAO.MakeTransient (reasonProposal);
        actions.Add ($"reason proposal {reasonProposal.Id} {proposalRange} removed");
      }
      else {
        reasonProposal.DateTimeRange = newRange;
        ModelDAOHelper.DAOFactory.ReasonProposalDAO.MakePersistent (reasonProposal);
        actions.Add ($"reason proposal {reasonProposal.Id} shortened from {proposalRange} to {newRange}");
      }

      var logMessage = $"Orphan reason proposal {reasonProposal.Id} {proposalRange} of modification {modificationId} stopped at {end:o} (UTC). {message}";
      var cancelRange = new UtcDateTimeRange (proposalRange
        .Intersects (new UtcDateTimeRange (end)));
      if (!cancelRange.IsEmpty ()) {
        var association = new ReasonMachineAssociation (machine, cancelRange);
        association.SetAutoReason (reason, reasonScore, reasonProposal.Kind.IsOverwriteRequired (), details);
        association.Kind = association.Kind
          .Add (ReasonMachineAssociationKind.Reset);
        association.Dynamic = null;
        association.Priority = Lemoine.Info.ConfigSet
          .LoadAndGet (AUTO_REASON_PRIORITY_KEY, AUTO_REASON_PRIORITY_DEFAULT);
        var resetModificationId = Insert (association);
        actions.Add ($"new modification {resetModificationId} (Reset) to reset the reason slots in {cancelRange}");
        var resetModification = FindById (resetModificationId, machine);
        if (resetModification is null) {
          log.Error ($"StopOrphanReasonProposal: the new reset modification {resetModificationId} was not found");
        }
        else {
          ModelDAOHelper.DAOFactory.AnalysisLogDAO.Add (resetModification, LogLevel.INFO, logMessage);
        }
      }

      var modification = ModelDAOHelper.DAOFactory.MachineModificationDAO
        .FindById (modificationId, machine);
      if (modification is not null) {
        ModelDAOHelper.DAOFactory.AnalysisLogDAO.Add (modification, LogLevel.INFO, logMessage);
      }

      return actions;
    }

    /// <summary>
    /// Insert a row in database that corresponds to a sub-modification
    /// </summary>
    /// <param name="association"></param>
    /// <param name="range"></param>
    /// <param name="preChange"></param>
    /// <param name="parent">optional: parent</param>
    /// <returns>persistent association</returns>
    public IMachineModification InsertSub (IReasonMachineAssociation association, UtcDateTimeRange range, Action<IReasonMachineAssociation> preChange, IMachineModification parent)
    {
      if (log.IsDebugEnabled) {
        log.Debug ($"InsertSub: parent.Id={((IDataWithId<long>)association).Id},Priority={association.Priority},StatusPriority={association.StatusPriority}");
      }

      IReasonMachineAssociation subModification = association.Clone (range);
      subModification.Priority = association.StatusPriority;
      preChange (subModification);
      var modificationId = Insert (subModification);

      var persistentSubModification = ModelDAOHelper.DAOFactory.MachineModificationDAO
          .FindById (modificationId, association.Machine);
      Debug.Assert (null != persistentSubModification);
      var mainModification = ((ReasonMachineAssociation)association).MainModification;
      persistentSubModification.Parent = parent ?? (mainModification ?? association);

      return persistentSubModification;
    }

    long Insert (IReasonMachineAssociation association)
    {
      Debug.Assert (null != association);
      Debug.Assert (null != association.Machine);

      if (log.IsDebugEnabled) {
        log.Debug ($"Insert: Create assocation with priority {association.Priority}");
      }

      MakePersistent (association);
      return ((IDataWithId<long>)association).Id;
    }

    /// <summary>
    /// Add in the request the machine id column
    /// </summary>
    /// <param name="machineId"></param>
    /// <returns></returns>
    protected internal override ICriterion GetMachineCriterion (int machineId)
    {
      return Restrictions.Conjunction ()
        .Add (MachineModificationDAO.GetMachineCriterionWithStatus (machineId))
        .Add (Restrictions.Eq ("Machine.Id", machineId));
    }

    /// <summary>
    /// Same criterion for the modifications without any status yet
    /// </summary>
    /// <param name="machineId"></param>
    /// <returns></returns>
    protected internal override ICriterion GetFallbackMachineCriterion (int machineId)
    {
      return Restrictions.Conjunction ()
        .Add (MachineModificationDAO.GetNoStatusCriterion (machineId))
        .Add (Restrictions.Eq ("Machine.Id", machineId));
    }

    /// <summary>
    /// <see cref="IReasonMachineAssociation"/>
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="modificationId"></param>
    /// <returns></returns>
    public IReasonMachineAssociation GetNextAncestorAuto (IMachine machine, long modificationId)
    {
      return NHibernateHelper.GetCurrentSession ()
        .CreateCriteria<ReasonMachineAssociation> ()
        .Add (Restrictions.Eq ("ModificationMachine", machine))
        .Add (Restrictions.Eq ("ModificationStatusMachine", machine))
        .Add (Restrictions.Eq ("Machine", machine))
        .Add (Restrictions.IsNull ("ParentGlobal"))
        .Add (Restrictions.IsNull ("ParentMachine"))
        .Add (Restrictions.Gt ("Id", modificationId))
        .Add (Restrictions.Disjunction ()
          .Add (Restrictions.Eq ("Kind", ReasonMachineAssociationKind.Auto))
          .Add (Restrictions.Eq ("Kind", ReasonMachineAssociationKind.AutoWithOverwriteRequired))
          )
        .AddOrder (Order.Asc ("Id"))
        .SetMaxResults (1)
        .UniqueResult<IReasonMachineAssociation> ();
    }

    /// <summary>
    /// <see cref="IReasonMachineAssociationDAO"/>
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="range"></param>
    /// <returns></returns>
    public IList<IReasonMachineAssociation> FindAppliedManualInRange (IMachine machine, UtcDateTimeRange range)
    {
      var criteria = NHibernateHelper.GetCurrentSession ()
        .CreateCriteria<ReasonMachineAssociation> ()
        .Add (Restrictions.Eq ("ModificationMachine", machine))
        .Add (Restrictions.Eq ("ModificationStatusMachine", machine))
        .Add (Restrictions.Eq ("Machine", machine))
        .Add (Restrictions.IsNull ("ParentGlobal"))
        .Add (Restrictions.IsNull ("ParentMachine"))
        .Add (ModificationDAO.GetNotInErrorCriterion ())
        .Add (ModificationDAO.GetNotNewCriterion ())
        .Add (ModificationDAO.GetNotNotApplicableCriterion ())
        .Add (InUtcRange (range))
        .Add (Restrictions.Eq ("Kind", ReasonMachineAssociationKind.Manual));
      if (range.Lower.HasValue) {
        criteria = criteria
          .Add (Restrictions.Disjunction ()
            .Add (Restrictions.IsNull ("AnalysisAppliedDateTime"))
            .Add (Restrictions.Gt ("AnalysisAppliedDateTime", range.Lower.Value))
          );
        var maxManualReasonDuration = Lemoine.Info.ConfigSet
          .LoadAndGet<TimeSpan> (MAX_MANUAL_REASON_DURATION_KEY,
          MAX_MANUAL_REASON_DURATION_DEFAULT);
        // ReasonMachineAssociation.Range.Lower must be after range.Lower-maxDuration
        var minStart = range.Lower.Value
          .Subtract (maxManualReasonDuration);
        criteria = criteria
          .Add (Restrictions.Ge ("Begin", (LowerBound<DateTime>)minStart));
      }
      return criteria
        .AddOrder (Order.Asc ("Id"))
        .AddOrder (Order.Asc ("DateTime"))
        .AddOrder (Order.Desc ("Priority"))
        .List<IReasonMachineAssociation> ();
    }

    /// <summary>
    /// <see cref="IReasonMachineAssociationDAO"/>
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="range"></param>
    /// <returns></returns>
    public IList<IReasonMachineAssociation> FindAppliedAutoInRange (IMachine machine, UtcDateTimeRange range)
    {
      var criteria = NHibernateHelper.GetCurrentSession ()
        .CreateCriteria<ReasonMachineAssociation> ()
        .Add (Restrictions.Eq ("ModificationMachine", machine))
        .Add (Restrictions.Eq ("ModificationStatusMachine", machine))
        .Add (Restrictions.Eq ("Machine", machine))
        .Add (Restrictions.IsNull ("ParentGlobal"))
        .Add (Restrictions.IsNull ("ParentMachine"))
        .Add (ModificationDAO.GetNotInErrorCriterion ())
        .Add (ModificationDAO.GetNotNewCriterion ())
        .Add (ModificationDAO.GetNotNotApplicableCriterion ())
        .Add (InUtcRange (range))
        .Add (Restrictions.In ("Kind", new ReasonMachineAssociationKind[] { ReasonMachineAssociationKind.Auto, ReasonMachineAssociationKind.AutoWithOverwriteRequired }));
      if (range.Lower.HasValue) {
        criteria = criteria
          .Add (Restrictions.Disjunction ()
            .Add (Restrictions.IsNull ("AnalysisAppliedDateTime"))
            .Add (Restrictions.Gt ("AnalysisAppliedDateTime", range.Lower.Value))
          );
        var maxAutoReasonDuration = Lemoine.Info.ConfigSet
          .LoadAndGet<TimeSpan> (MAX_AUTO_REASON_DURATION_KEY,
          MAX_AUTO_REASON_DURATION_DEFAULT);
        // ReasonMachineAssociation.Range.Lower must be after range.Lower-maxDuration
        var minStart = range.Lower.Value
          .Subtract (maxAutoReasonDuration);
        criteria = criteria
          .Add (Restrictions.Ge ("Begin", (LowerBound<DateTime>)minStart));
      }
      return criteria
        .AddOrder (Order.Asc ("Id"))
        .AddOrder (Order.Asc ("DateTime"))
        .AddOrder (Order.Desc ("Priority"))
        .List<IReasonMachineAssociation> ();
    }

    /// <summary>
    /// Range criterion with UTC date/times
    /// </summary>
    /// <param name="range"></param>
    /// <returns></returns>
    internal static AbstractCriterion InUtcRange (UtcDateTimeRange range)
    {
      if ((null == range) || (range.IsEmpty ())) {
        return Expression.Sql ("FALSE");
      }

      if (!range.Lower.HasValue && !range.Upper.HasValue) {
        return Restrictions.IsNotNull ("Begin");
      }

      // From constraint
      Junction result = Restrictions.Conjunction ();
      if (range.Lower.HasValue) {
        result = result
          .Add (Restrictions.Disjunction ()
                .Add (Restrictions.IsNull ("End"))
                .Add (Restrictions.Gt ("End",
                                       (UpperBound<DateTime>)range.Lower.Value)));
      }

      // To constraint
      if (range.Upper.HasValue) {
        result = result
          .Add (Restrictions.Lt ("Begin",
                                 (LowerBound<DateTime>)range.Upper.Value));
      }

      return result;
    }
  }
}
