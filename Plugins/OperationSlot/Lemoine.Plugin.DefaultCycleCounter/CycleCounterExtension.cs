// Copyright (C) 2009-2023 Lemoine Automation Technologies
// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Lemoine.Business.Operation;
using Lemoine.Core.Log;
using Lemoine.Extensions.Business.Operation;
using Lemoine.Model;
using Lemoine.ModelDAO;

namespace Lemoine.Plugin.DefaultCycleCounter
{
  /// <summary>
  /// Cycle counter extension from the operation cycles
  ///
  /// Note: an instance of this extension is cached and shared by all the requests of a machine,
  /// which may run in parallel. The pre-loaded data are kept from one call to another:
  /// all their associations are initialized in the session that loads them,
  /// so that no lazy loading is triggered later on a session that is closed or used by another request
  /// (else the database connection may be lost)
  /// </summary>
  public class CycleCounterExtension
    : Lemoine.Extensions.NotConfigurableExtension
    , ICycleCounterExtension
  {
    readonly ILog log = LogManager.GetLogger (typeof (CycleCounterExtension).FullName);

    /// <summary>
    /// Immutable pre-loaded data
    /// </summary>
    sealed class PreLoad
    {
      public PreLoad (UtcDateTimeRange range, IList<IOperationCycle> data)
      {
        this.Range = range;
        this.Data = data;
      }

      public UtcDateTimeRange Range { get; }
      public IList<IOperationCycle> Data { get; }
    }

    IMonitoredMachine m_machine;

    volatile PreLoad m_preLoad = null;

    public double Score => 10.0;

    public bool Initialize (IMonitoredMachine machine)
    {
      Debug.Assert (null != machine);

      if (null == machine) {
        log.Fatal ("Initialize: machine is null");
        throw new ArgumentNullException ("machine");
      }

      m_machine = machine;

      return true;
    }

    public async Task<IEnumerable<CycleCounterValue>> GetNumberOfCyclesAsync (UtcDateTimeRange range, UtcDateTimeRange preLoadRange = null)
    {
      if (range.IsEmpty ()) {
        if (log.IsDebugEnabled) {
          log.Debug ($"GetNumberOfPiecesAsync: empty range");
        }
        return new List<CycleCounterValue> ();
      }

      if (!range.Lower.HasValue) {
        if (log.IsDebugEnabled) {
          log.Debug ($"GetNumberOfPiecesAsync: no lower bound in range {range}");
        }
        throw new ArgumentException ("No lower bound in range", "range");
      }

      if (System.DateTime.UtcNow <= range.Lower.Value) {
        if (log.IsDebugEnabled) {
          log.Debug ($"GetNumberOfPiecesAsync: range {range} after now => return an empty list");
        }
        return new List<CycleCounterValue> ();
      }

      if ((null != preLoadRange) && (!preLoadRange.ContainsRange (range))) {
        log.Fatal ($"GetNumberOfCyclesAsync: invalid argument combination range {range} VS preLoadRange {preLoadRange} => de-activate preLoadRange");
        Debug.Assert (false);
        preLoadRange = null;
      }

      // Detection date/time: lazy, specific to this call
      var detectionDateTime = new Lazy<DateTime?> (GetDetectionDateTime);

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("Plugin.DefaultCycleCounter.CycleCounter")) {

          // Read m_preLoad only once: it may be replaced by a parallel request
          var preLoad = m_preLoad;
          if ((null != preLoadRange)
            && ((preLoad is null) || !preLoad.Range.ContainsRange (preLoadRange))) {
            preLoad = new PreLoad (preLoadRange, await FindOperationCyclesAsync (preLoadRange));
            m_preLoad = preLoad;
          }

          IEnumerable<IOperationCycle> operationCycles;
          if ((null != preLoadRange) && (null != preLoad) && preLoad.Range.ContainsRange (preLoadRange)) {
            operationCycles = preLoad.Data
              .Where (c => range.ContainsElement (c.DateTime));
          }
          else {
            operationCycles = await FindOperationCyclesAsync (range);
          }

          operationCycles = operationCycles.Where (c => c.Full);

          var withOperationSlot = operationCycles
            .Where (c => (null != c.OperationSlot))
            .GroupBy (c => (operation: c.OperationSlot.Operation, manufacturingOrder: c.OperationSlot.ManufacturingOrder))
            .Select (x => new CycleCounterValue (x.Key.operation, x.Key.manufacturingOrder, GetDuration (x, range), x.Count (), x.Count (c => c.Quantity.HasValue), x.Where (c => c.Quantity.HasValue).Sum (c => c.Quantity.Value), GetInProgress (x, range, detectionDateTime)));
          var withoutOperationSlot = operationCycles
            .Where (c => (null == c.OperationSlot))
            .Select (x => new CycleCounterValue (null, null, GetDuration (x), 1, x.Quantity.HasValue ? 1 : 0, x.Quantity.HasValue ? x.Quantity.Value : 0, GetInProgress (new List<IOperationCycle> { x }, range, detectionDateTime)));
          var result = withOperationSlot.Concat (withoutOperationSlot);
          return result.ToList (); // To initialize all the data in this session and not later (IEnumerable is lazy)
        }
      }
    }

    /// <summary>
    /// Find the operation cycles in the specified range
    /// and initialize their associations that are used later,
    /// because the operation cycles may be kept in m_preLoad
    /// and the operations and manufacturing orders are kept in the cached <see cref="CycleCounterValue"/>
    /// </summary>
    /// <param name="range"></param>
    /// <returns></returns>
    async Task<IList<IOperationCycle>> FindOperationCyclesAsync (UtcDateTimeRange range)
    {
      var operationCycles = await ModelDAOHelper.DAOFactory.OperationCycleDAO
        .FindOverlapsRangeAsync (m_machine, range);
      foreach (var operationCycle in operationCycles) {
        var operationSlot = operationCycle.OperationSlot;
        if (operationSlot is null) {
          continue;
        }
        ModelDAOHelper.DAOFactory.Initialize (operationSlot);
        if (null != operationSlot.Operation) {
          ModelDAOHelper.DAOFactory.Initialize (operationSlot.Operation);
        }
        if (null != operationSlot.ManufacturingOrder) {
          ModelDAOHelper.DAOFactory.Initialize (operationSlot.ManufacturingOrder);
        }
      }
      return operationCycles.ToList ();
    }

    TimeSpan GetDuration (IEnumerable<IOperationCycle> operationCycles, UtcDateTimeRange range)
    {
      var seconds = operationCycles
        .GroupBy (x => x.OperationSlot)
        .Sum (x => GetEffectiveDuration (x.Key, range).TotalSeconds);
      if (log.IsDebugEnabled) {
        log.Debug ($"GetDuration: for a set of operation cycles with operation slot in range {range}, {seconds}s");
      }
      return TimeSpan.FromSeconds (seconds);
    }

    TimeSpan GetDuration (IOperationCycle operationCycleWithoutOperationSlot)
    {
      if (operationCycleWithoutOperationSlot.End.HasValue && operationCycleWithoutOperationSlot.Begin.HasValue) {
        return operationCycleWithoutOperationSlot.End.Value
          .Subtract (operationCycleWithoutOperationSlot.Begin.Value);
      }
      return TimeSpan.FromSeconds (0);
    }

    bool GetInProgress (IEnumerable<IOperationCycle> operationCycles, UtcDateTimeRange range, Lazy<DateTime?> lazyDetectionDateTime)
    {
      var detectionDateTime = lazyDetectionDateTime.Value;

      if (!detectionDateTime.HasValue) {
        log.Error ("GetInProgress: detection date/time is not known");
        return false;
      }

      if (Bound.Compare<DateTime> (range.Upper, detectionDateTime.Value) <= 0) {
        return false;
      }

      return operationCycles
        .GroupBy (x => x.OperationSlot?.Id ?? 0)
        .Any (x => IsInProgress (x.Select (y => y.OperationSlot).First (), detectionDateTime.Value));
    }

    bool IsInProgress (IOperationSlot operationSlot, DateTime detectionDateTime)
    {
      if (null == operationSlot) {
        return false;
      }

      return Bound.Compare<DateTime> (detectionDateTime, operationSlot.DateTimeRange.Upper) <= 0;
    }

    TimeSpan GetEffectiveDuration (IOperationSlot operationSlot, UtcDateTimeRange range)
    {
      Debug.Assert (operationSlot.DateTimeRange.Lower.HasValue);

      var intersection = new UtcDateTimeRange (operationSlot.DateTimeRange.Intersects (range));
      if (intersection.IsEmpty ()) {
        if (log.IsWarnEnabled) {
          log.Warn ($"GetEffectiveDuration: unexpected ? intersection between range={range} and operation slot {operationSlot.Id} with range {operationSlot.DateTimeRange} is empty => return 0:00:00");
        }
        return TimeSpan.FromTicks (0);
      }

      if (log.IsDebugEnabled) {
        log.Debug ($"GetEffectiveDuration: consider intersection={intersection} for range={range} and operation slot {operationSlot.Id} with range {operationSlot.DateTimeRange}");
      }

      var now = System.DateTime.UtcNow;
      if (intersection.Upper.HasValue && intersection.Upper.Value < now) {
        Debug.Assert (intersection.Duration.HasValue);
        return intersection.Duration.Value;
      }
      else {
        Debug.Assert (intersection.Lower.HasValue);
        return now.Subtract (intersection.Lower.Value);
      }
    }

    DateTime? GetDetectionDateTime ()
    {
      var cycleDetectionStatusRequest = new CycleDetectionStatus (m_machine);
      var cycleDetectionStatus = Lemoine.Business.ServiceProvider
        .Get (cycleDetectionStatusRequest);
      if (!cycleDetectionStatus.HasValue) {
        return null;
      }

      var operationDetectionStatusRequest = new OperationDetectionStatus (m_machine);
      var operationDetectionStatus = Lemoine.Business.ServiceProvider
        .Get (operationDetectionStatusRequest);
      if (!operationDetectionStatus.HasValue) {
        return null;
      }

      return operationDetectionStatus.Value < cycleDetectionStatus.Value
        ? operationDetectionStatus.Value
        : cycleDetectionStatus.Value;
    }
  }
}
