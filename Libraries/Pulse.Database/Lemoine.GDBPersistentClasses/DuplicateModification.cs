// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using Lemoine.Business.DynamicTimes;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Info;
using Lemoine.Model;
using NHibernate;
using NHibernate.Criterion;

namespace Lemoine.GDBPersistentClasses
{
  /// <summary>
  /// Methods to detect that a root machine association with a dynamic time is equivalent
  /// to another one that is already being processed (see <see cref="AnalysisStatus.Duplicate"/>
  /// and <see cref="AnalysisStatus.DuplicatePending"/>)
  /// </summary>
  internal static class DuplicateModification
  {
    /// <summary>
    /// Set the status Duplicate to a modification with a dynamic time
    /// when an equivalent modification is already being processed
    /// </summary>
    static readonly string ACTIVE_KEY = "Analysis.DuplicateModification.Active";
    static readonly bool ACTIVE_DEFAULT = true;

    static readonly AnalysisStatus[] BEING_PROCESSED_STATUSES = Enum.GetValues (typeof (AnalysisStatus))
      .Cast<AnalysisStatus> ()
      .Where (s => s.IsWaitingOrNotCompleted () && !s.IsNew ())
      .ToArray ();

    static readonly AnalysisStatus[] APPLIED_STATUSES = new AnalysisStatus[] { AnalysisStatus.Done, AnalysisStatus.DonePurge };

    /// <summary>
    /// Maximum number of completed modifications to consider once a modification does not wait any more
    /// </summary>
    static readonly int MAX_APPLIED_MODIFICATIONS = 100;

    static readonly ILog log = LogManager.GetLogger (typeof (DuplicateModification).FullName);

    /// <summary>
    /// Is the detection of the duplicate modifications active?
    /// </summary>
    /// <returns></returns>
    internal static bool IsActive () => ConfigSet.LoadAndGet (ACTIVE_KEY, ACTIVE_DEFAULT);

    /// <summary>
    /// Is it a root modification for which nothing was done yet,
    /// because it is new or because it was only waiting for another modification?
    /// </summary>
    /// <param name="modification">not null</param>
    /// <returns></returns>
    internal static bool IsNotStartedRoot (IModification modification)
      => (null == modification.Parent)
      && (modification.AnalysisStatus.IsNew () || AnalysisStatus.DuplicatePending.Equals (modification.AnalysisStatus));

    /// <summary>
    /// Find a modification that is being processed and that is equivalent to the specified one,
    /// or that may be equivalent, which is not known yet
    ///
    /// If the specified modification was waiting and if there is nothing to wait for any more,
    /// the modifications that were completed in the meantime are considered as well
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="association">persistent, with a start</param>
    /// <param name="compare">compare the specified association with another one that does not start after it</param>
    /// <returns>Yes or Pending with a not null modification, or No with null</returns>
    internal static (DynamicTimeEquivalence Equivalence, T Modification) FindEquivalent<T> (T association, Func<T, DynamicTimeEquivalence> compare)
      where T : MachineAssociation
    {
      var pending = default (T);
      foreach (var other in FindBeingProcessed (association)) {
        switch (compare (other)) {
        case DynamicTimeEquivalence.Yes:
          return (DynamicTimeEquivalence.Yes, other);
        case DynamicTimeEquivalence.Pending:
          pending = pending ?? other;
          break;
        default:
          break;
        }
      }
      if (null != pending) {
        return (DynamicTimeEquivalence.Pending, pending);
      }

      if (AnalysisStatus.DuplicatePending == association.AnalysisStatus) {
        // Note: if the equivalence is still unknown while the other modification is completed,
        // there is nothing to wait for any more: the association must be processed
        var applied = FindApplied (association)
          .FirstOrDefault (x => DynamicTimeEquivalence.Yes == compare (x));
        if (null != applied) {
          return (DynamicTimeEquivalence.Yes, applied);
        }
      }

      return (DynamicTimeEquivalence.No, null);
    }

    /// <summary>
    /// Get the last root associations that were successfully completed
    /// and that start before or at the same time as the specified association
    /// </summary>
    static IEnumerable<T> FindApplied<T> (T association)
      where T : MachineAssociation
      => CreateRootCriteria<T> (association.Machine)
      .Add (Restrictions.In ("AnalysisStatus", APPLIED_STATUSES))
      .Add (Restrictions.Le ("Begin", (LowerBound<DateTime>)association.Begin.Value))
      .AddOrder (Order.Desc ("Begin"))
      .AddOrder (Order.Desc ("Id"))
      .SetMaxResults (MAX_APPLIED_MODIFICATIONS)
      .List<T> ();

    /// <summary>
    /// Get the root associations that are being processed (not new and not completed)
    /// and that start before or at the same time as the specified association
    ///
    /// The ones that are only waiting (DuplicatePending) are returned only if they were created before,
    /// so that two modifications never wait for each other
    /// </summary>
    static IEnumerable<T> FindBeingProcessed<T> (T association)
      where T : MachineAssociation
    {
      Debug.Assert (association.Begin.HasValue);

      return CreateRootCriteria<T> (association.Machine)
        .Add (Restrictions.In ("AnalysisStatus", BEING_PROCESSED_STATUSES))
        .Add (Restrictions.Not (Restrictions.Eq ("Id", association.Id)))
        .Add (Restrictions.Le ("Begin", (LowerBound<DateTime>)association.Begin.Value))
        .AddOrder (Order.Asc ("Id"))
        .List<T> ()
        .Where (x => (AnalysisStatus.DuplicatePending != x.AnalysisStatus) || (x.Id < association.Id))
        .Where (x => IsSuccessPossible (x));
    }

    /// <summary>
    /// Get the root associations that were created between two modifications and that overlap the specified range,
    /// except the duplicate ones, since nothing was applied for them
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="machine">not null</param>
    /// <param name="afterId"></param>
    /// <param name="beforeId"></param>
    /// <param name="range">not empty</param>
    /// <returns></returns>
    internal static IEnumerable<T> FindBetween<T> (IMachine machine, long afterId, long beforeId, UtcDateTimeRange range)
      where T : MachineAssociation
    {
      if (beforeId <= afterId) {
        return Enumerable.Empty<T> ();
      }

      // The modifications without any status yet are new: they must be returned too
      return MachineModificationDAO.ListWithOptionalStatus<T> (machine.Id,
        () => CreateAnyStatusRootCriteria<T> (machine)
          .Add (Restrictions.Gt ("Id", afterId))
          .Add (Restrictions.Lt ("Id", beforeId))
          .Add (ReasonMachineAssociationDAO.InUtcRange (range)))
        .Where (x => AnalysisStatus.Duplicate != x.AnalysisStatus);
    }

    /// <summary>
    /// Root associations with a status
    /// </summary>
    static ICriteria CreateRootCriteria<T> (IMachine machine)
      where T : MachineAssociation
      => CreateAnyStatusRootCriteria<T> (machine)
      .Add (MachineModificationDAO.GetMachineCriterionWithStatus (machine.Id));

    static ICriteria CreateAnyStatusRootCriteria<T> (IMachine machine)
      where T : MachineAssociation
      => NHibernateHelper.GetCurrentSession ()
      .CreateCriteria<T> ()
      .Add (Restrictions.Eq ("Machine.Id", machine.Id))
      .Add (Restrictions.IsNull ("ParentGlobal"))
      .Add (Restrictions.IsNull ("ParentMachine"));

    /// <summary>
    /// May the modification still be completed successfully?
    ///
    /// Not if it is about to be cancelled, in error or not applicable
    /// </summary>
    static bool IsSuccessPossible (IModification modification)
    {
      var nextStatus = modification.NextAnalysisStatus;
      if (nextStatus.HasValue
        && (AnalysisStatus.Done != nextStatus.Value) && (AnalysisStatus.DonePurge != nextStatus.Value)) {
        return false;
      }
      if (!modification.AnalysisSubModifications) {
        return true;
      }
      return modification.SubModifications.All (x => !x.AnalysisStatus.IsInError ()
        && (AnalysisStatus.NotApplicable != x.AnalysisStatus)
        && (AnalysisStatus.AncestorNotApplicable != x.AnalysisStatus)
        && IsSuccessPossible (x));
    }

    /// <summary>
    /// Are the common parameters of two associations the same? (machine, end and option)
    /// </summary>
    /// <param name="a"></param>
    /// <param name="b"></param>
    /// <returns></returns>
    internal static bool AreCommonParametersEqual (MachineAssociation a, MachineAssociation b)
      => (a.Machine.Id == b.Machine.Id)
      && (0 == Bound.Compare<DateTime> (a.End, b.End))
      && ((a.Option ?? 0) == (b.Option ?? 0));

    /// <summary>
    /// Compare two texts, no difference being made between null and empty
    /// </summary>
    /// <param name="a"></param>
    /// <param name="b"></param>
    /// <returns></returns>
    internal static bool AreTextsEqual (string a, string b)
      => string.Equals (a ?? "", b ?? "", StringComparison.Ordinal);

    /// <summary>
    /// Once their parameters (including the end and the dynamic times) were checked to be the same,
    /// check the dynamic times return the same results for the two associations
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="dynamicStart">nullable</param>
    /// <param name="dynamicEnd">nullable</param>
    /// <param name="range1">range to use for the computation of the dynamic time of the first association</param>
    /// <param name="range2">range to use for the computation of the dynamic time of the second association</param>
    /// <returns></returns>
    internal static DynamicTimeEquivalence AreDynamicTimesEquivalent (IMachine machine, string dynamicStart, string dynamicEnd, UtcDateTimeRange range1, UtcDateTimeRange range2)
    {
      if (0 == Bound.Compare<DateTime> (range1.Lower, range2.Lower)) {
        return DynamicTimeEquivalence.Yes;
      }
      try {
        if (!string.IsNullOrEmpty (dynamicStart)) {
          // The dynamic end, if any, is requested from the dynamic start: only the dynamic start must be checked.
          // Note: there is no limit for a dynamic start
          return DynamicTime
            .AreEquivalent (dynamicStart, machine, new UtcDateTimeRange (range1.Lower), new UtcDateTimeRange (range2.Lower));
        }
        return DynamicTime
          .AreEquivalent (dynamicEnd, machine, range1, range2);
      }
      catch (NoDynamicTime ex) { // The error is managed later by the normal process
        log.Error ($"AreDynamicTimesEquivalent: unknown dynamic time {dynamicStart},{dynamicEnd}", ex);
        return DynamicTimeEquivalence.No;
      }
    }
  }
}
