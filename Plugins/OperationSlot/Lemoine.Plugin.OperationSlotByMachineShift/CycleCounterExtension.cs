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

namespace Lemoine.Plugin.OperationSlotByMachineShift
{
  /// <summary>
  /// Cycle counter extension from the operation slots that are split by machine shift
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

    static readonly string MIN_SHIFT_DURATION_KEY = "Plugin.ShortCyclesByMachineShift.MinShiftDuration";
    static readonly TimeSpan MIN_SHIFT_DURATION_DEFAULT = TimeSpan.FromHours (6);

    /// <summary>
    /// Immutable pre-loaded data
    /// </summary>
    sealed class PreLoad
    {
      public PreLoad (UtcDateTimeRange range, IList<IOperationSlot> data)
      {
        this.Range = range;
        this.Data = data;
      }

      public UtcDateTimeRange Range { get; }
      public IList<IOperationSlot> Data { get; }
    }

    IMonitoredMachine m_machine;

    volatile PreLoad m_preLoad = null;

    public double Score => 300.0;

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
          log.Debug ($"GetNumberOfCyclesAsync: empty range");
        }
        return new List<CycleCounterValue> ();
      }

      if (!range.Lower.HasValue) {
        if (log.IsDebugEnabled) {
          log.Debug ($"GetNumberOfCyclesAsync: no lower bound in range {range}");
        }
        throw new ArgumentException ("No lower bound in range", "range");
      }

      if (System.DateTime.UtcNow <= range.Lower.Value) {
        if (log.IsDebugEnabled) {
          log.Debug ($"GetNumberOfCyclesAsync: range {range} after now => return an empty list");
        }
        return new List<CycleCounterValue> ();
      }

      if ((null != preLoadRange) && (!preLoadRange.ContainsRange (range))) {
        log.Fatal ($"GetNumberOfCyclesAsync: invalid argument combination range {range} VS preLoadRange {preLoadRange} => de-activate preLoadRange");
        Debug.Assert (false);
        preLoadRange = null;
      }

      if (range.Upper.HasValue) {
        var rangeDuration = range.Duration.Value;
        var minShiftDuration = Lemoine.Info.ConfigSet
          .LoadAndGet (MIN_SHIFT_DURATION_KEY, MIN_SHIFT_DURATION_DEFAULT);
        if (rangeDuration < minShiftDuration) {
          if (log.IsDebugEnabled) {
            log.Debug ($"GetNumberOfCyclesAsync: range duration {rangeDuration} of range {range} is shorter than min shift duration {minShiftDuration} => return an exception");
          }
          throw new ArgumentException ("Range duration shorter than min shift duration", "range");
        }
      }

      // Detection date/time: lazy, specific to this call
      var detectionDateTime = new Lazy<DateTime?> (GetDetectionDateTime);

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("Plugin.OperationSlotByMachineShift.CycleCounter")) {
          // Read m_preLoad only once: it may be replaced by a parallel request
          var preLoad = m_preLoad;
          IOperationSlot operationSlotAtStart = await GetOperationSlotAtStartAsync (range, preLoad);
          if ((operationSlotAtStart is null) || !Bound.Equals<DateTime> (range.Lower, operationSlotAtStart.DateTimeRange.Lower)) {
            if (log.IsDebugEnabled) {
              log.Debug ($"GetNumberOfCyclesAsync: operation slot at {range.Lower} starts at {operationSlotAtStart?.DateTimeRange?.Lower} => give up");
            }
            throw new Exception ($"Lower bound does not match an operation slot");
          }
          Debug.Assert (null != operationSlotAtStart);
          IOperationSlot operationSlotAtEnd = null;
          if (range.Upper.HasValue && (range.Upper.Value < System.DateTime.UtcNow)
            && !Bound.Equals<DateTime> (operationSlotAtStart.DateTimeRange.Upper, range.Upper)) {
            operationSlotAtEnd = GetOperationSlotWithEnd (range, preLoad);
            if ((null == operationSlotAtEnd) || !Bound.Equals<DateTime> (range.Upper, operationSlotAtEnd.DateTimeRange.Upper)) {
              if (log.IsDebugEnabled) {
                log.Debug ($"GetNumberOfCyclesAsync: no operation slot with end {range.Upper} => give up");
              }
              throw new Exception ($"Upper bound does not match an operation slot");
            }
          }

          if ((null != preLoadRange)
            && ((preLoad is null) || !preLoad.Range.ContainsRange (preLoadRange))) {
            var preLoadData = (await FindOperationSlotsOverlapsRangeAsync (preLoadRange, operationSlotAtStart, operationSlotAtEnd, preLoad)).ToList ();
            InitializeAssociations (preLoadData);
            preLoad = new PreLoad (preLoadRange, preLoadData);
            m_preLoad = preLoad;
          }

          var operationSlots = (await FindOperationSlotsOverlapsRangeAsync (range, operationSlotAtStart, operationSlotAtEnd, preLoad)).ToList ();
          // The operations and manufacturing orders are kept in the cached CycleCounterValue: initialize them in this session
          InitializeAssociations (operationSlots);
          var result = operationSlots
            .GroupBy (x => (operation: x.Operation, manufacturingOrder: x.ManufacturingOrder))
            .Select (x => new CycleCounterValue (x.Key.operation, x.Key.manufacturingOrder, TimeSpan.FromSeconds (x.Sum (y => GetEffectiveDuration (y).TotalSeconds)), x.Sum (y => y.TotalCycles), x.Sum (y => y.AdjustedCycles), x.Sum (y => y.AdjustedQuantity), x.OrderByDescending (y => y.DateTimeRange).Any (y => IsInProgress (y, detectionDateTime))));
          return result.ToList (); // To initialize all the data in this session and not later (IEnumerable is lazy)
        }
      }
    }

    /// <summary>
    /// Initialize the associations of the operation slots that are used later
    /// </summary>
    /// <param name="operationSlots"></param>
    void InitializeAssociations (IEnumerable<IOperationSlot> operationSlots)
    {
      foreach (var operationSlot in operationSlots) {
        if (null != operationSlot.Operation) {
          ModelDAOHelper.DAOFactory.Initialize (operationSlot.Operation);
        }
        if (null != operationSlot.ManufacturingOrder) {
          ModelDAOHelper.DAOFactory.Initialize (operationSlot.ManufacturingOrder);
        }
      }
    }

    async Task<IOperationSlot> GetOperationSlotAtStartAsync (UtcDateTimeRange range, PreLoad preLoad)
    {
      var start = range.Lower.Value;

      if ((null != preLoad) && preLoad.Range.ContainsElement (start)) {
        return preLoad.Data
          .FirstOrDefault (s => s.DateTimeRange.ContainsElement (start));
      }

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        return await ModelDAOHelper.DAOFactory.OperationSlotDAO
          .FindAtAsync (m_machine, range.Lower);
      }
    }

    IOperationSlot GetOperationSlotWithEnd (UtcDateTimeRange range, PreLoad preLoad)
    {
      Debug.Assert (range.Upper.HasValue);

      var end = range.Upper.Value;

      if ((null != preLoad)
        && new UtcDateTimeRange (preLoad.Range.Lower, preLoad.Range.Upper, "(]")
        .ContainsElement (end)) {
        return preLoad.Data
          .FirstOrDefault (s => Bound.Equals (s.DateTimeRange.Upper, end));
      }

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        return ModelDAOHelper.DAOFactory.OperationSlotDAO
          .FindWithEnd (m_machine, range.Upper.Value);
      }
    }

    async Task<IEnumerable<IOperationSlot>> FindOperationSlotsOverlapsRangeAsync (UtcDateTimeRange range, IOperationSlot operationSlotAtStart, IOperationSlot operationSlotAtEnd, PreLoad preLoad)
    {
      Debug.Assert (!range.IsEmpty ());
      Debug.Assert (null != operationSlotAtStart);

      if ((null != preLoad) && preLoad.Range.ContainsRange (range)) {
        return preLoad.Data
          .Where (s => s.DateTimeRange.Overlaps (range));
      }

      IEnumerable<IOperationSlot> operationSlots = new List<IOperationSlot> { operationSlotAtStart };
      if (operationSlotAtStart.DateTimeRange.Upper.HasValue) {
        var newRange = new UtcDateTimeRange (operationSlotAtStart.DateTimeRange.Upper.Value, range.Upper, !operationSlotAtStart.DateTimeRange.UpperInclusive, range.UpperInclusive);
        if (!newRange.IsEmpty ()) {
          if (null != operationSlotAtEnd) {
            Debug.Assert (operationSlotAtEnd.DateTimeRange.Lower.HasValue);
            newRange = new UtcDateTimeRange (newRange.Lower, operationSlotAtEnd.DateTimeRange.Lower.Value, newRange.LowerInclusive, !operationSlotAtEnd.DateTimeRange.LowerInclusive);
          }
        }
        if (!newRange.IsEmpty ()) {
          using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
            var otherOperationSlots = await ModelDAOHelper.DAOFactory.OperationSlotDAO
              .FindOverlapsRangeAsync (m_machine, newRange);
            operationSlots = operationSlots.Concat (otherOperationSlots);
          }
        }
        if (null != operationSlotAtEnd) {
          operationSlots = operationSlots.Concat (new List<IOperationSlot> { operationSlotAtEnd});
        }
      }

      return operationSlots;
    }

    TimeSpan GetEffectiveDuration (IOperationSlot operationSlot)
    {
      Debug.Assert (operationSlot.DateTimeRange.Lower.HasValue);

      var now = System.DateTime.UtcNow;
      if (operationSlot.DateTimeRange.Upper.HasValue && operationSlot.DateTimeRange.Upper.Value < now) {
        return operationSlot.DateTimeRange.Duration.Value;
      }
      else {
        return now.Subtract (operationSlot.DateTimeRange.Lower.Value);
      }
    }

    bool IsInProgress (IOperationSlot operationSlot, Lazy<DateTime?> lazyDetectionDateTime)
    {
      Debug.Assert (null != operationSlot);

      var detectionDateTime = lazyDetectionDateTime.Value;
      if (!detectionDateTime.HasValue) {
        log.Error ("IsInProgress: detection date/time is not known");
        return false;
      }

      return Bound.Compare<DateTime> (detectionDateTime.Value, operationSlot.DateTimeRange.Upper) <= 0;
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
