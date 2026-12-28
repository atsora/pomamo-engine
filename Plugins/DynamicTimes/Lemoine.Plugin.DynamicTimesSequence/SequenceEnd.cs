// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Lemoine.Core.Log;
using Lemoine.ModelDAO;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Model;
using Lemoine.Core.Cache;

namespace Lemoine.Plugin.DynamicTimesSequence
{
  /// <summary>
  /// Sequence end dynamic time.
  /// 
  /// The parameter is the machine module id. If not set, the main machine module is considered.
  /// 
  /// The sequence must exist already at the specified time (usually it starts at the specified time).
  /// </summary>
  public class SequenceEnd
    : Lemoine.Extensions.NotConfigurableExtension
    , IDynamicTimeExtension
  {
    ILog log = LogManager.GetLogger (typeof (SequenceEnd).FullName);

    IMachineModule m_machineModule;

    public IMachine Machine
    {
      get; private set;
    }

    public string Name
    {
      get
      {
        return "SequenceEnd";
      }
    }

    public bool IsApplicable ()
    {
      return true;
    }

    public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime)
    {
      var operationDetectionDateTime = GetOperationDetectionDateTime ();
      if (!operationDetectionDateTime.HasValue
        || (operationDetectionDateTime.Value < dateTime)) {
        if (log.IsDebugEnabled) {
          log.Debug ($"IsApplicableAt: operation detection date/time={operationDetectionDateTime} VS dateTime={dateTime} => Pending");
        }
        return DynamicTimeApplicableStatus.Pending;
      }

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("DynamicTimesSequence.SequenceEnd.IsApplicableAt")) {
          var sequenceSlot = ModelDAOHelper.DAOFactory.SequenceSlotDAO
            .FindAtWithSequence (m_machineModule, dateTime);
          if (null != sequenceSlot) {
            return DynamicTimeApplicableStatus.YesAtDateTime;
          }
          else {
            return DynamicTimeApplicableStatus.NoAtDateTime;
          }
        }
      }
    }

    public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("DynamicTimesSequence.SequenceEnd")) {
          var sequenceSlots = ModelDAOHelper.DAOFactory.SequenceSlotDAO
            .FindAllAtAndAfter (m_machineModule, dateTime, 2);
          if (!sequenceSlots.Any ()) {
            var operationDetectionDateTime = GetOperationDetectionDateTime ();
            if (!operationDetectionDateTime.HasValue
              || (operationDetectionDateTime.Value < dateTime)) {
              if (log.IsDebugEnabled) {
                log.Debug ($"Get: no sequence at {dateTime} (and after) and detection date/time {operationDetectionDateTime} older => pending");
              }
              return this.CreatePending ();
            }
            else {
              if (log.IsErrorEnabled) {
                log.Error ($"Get: there is no sequence at {dateTime} (and after) with detection date/time {operationDetectionDateTime} => not applicable");
              }
              return this.CreateNotApplicable ();
            }
          }
          var sequenceAt = sequenceSlots.FirstOrDefault (s => (null != s.Sequence) && s.DateTimeRange.ContainsElement (dateTime));
          if (null != sequenceAt) {
            var nextSequence = sequenceSlots.FirstOrDefault (s => s.Id != sequenceAt.Id);
            if (null != nextSequence) {
              if (log.IsDebugEnabled) {
                log.Debug ($"Get: sequence at range is {sequenceAt.DateTimeRange} with a next sequence => return {sequenceAt.EndDateTime}");
              }
              Debug.Assert (sequenceAt.EndDateTime.HasValue);
              return this.CreateFinal (sequenceAt.EndDateTime.Value);
            }
            else { // null == nextSequence
              var operationDetectionDateTime = GetOperationDetectionDateTime ();
              if (operationDetectionDateTime.HasValue
                && (Bound.Compare<DateTime> (sequenceAt.EndDateTime, operationDetectionDateTime.Value) < 0)) {
                if (log.IsDebugEnabled) {
                  log.Debug ($"Get: sequence end {sequenceAt.EndDateTime} is before operation detection date/time, it can be returned");
                }
                Debug.Assert (sequenceAt.EndDateTime.HasValue);
                return this.CreateFinal (sequenceAt.EndDateTime.Value);
              }
              else {
                if (log.IsDebugEnabled) {
                  log.Debug ($"Get: operation detection date/time {operationDetectionDateTime} before or equal sequence end date/time {sequenceAt.EndDateTime} => pending");
                }
                return this.CreatePending ();
              }
            }
          }
          else { // null == SequenceAt
            if (log.IsErrorEnabled) {
              log.Error ($"Get: there is no sequence at {dateTime} (but there are some after) => not applicable");
            }
            return this.CreateNotApplicable ();
          }
        }
      }
    }

    DateTime? GetOperationDetectionDateTime ()
    {
      var operationDetectionStatusRequest = new Lemoine.Business.Operation
        .OperationDetectionStatus (this.Machine);
      var operationDetectionStatus = Business.ServiceProvider
        .Get<DateTime?> (operationDetectionStatusRequest);
      return operationDetectionStatus;
    }

    /// <summary>
    /// <see cref="IDynamicTimeExtension"/>
    ///
    /// This is the same result for all the starts in the same sequence.
    /// If it is not known yet, the sequence must not be able to end any more between the two starts
    /// </summary>
    /// <param name="range1"></param>
    /// <param name="range2"></param>
    /// <returns></returns>
    public DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
    {
      // To be read before the sequence slots: else a sequence end that is detected in the meantime would be missed
      var operationDetectionDateTime = GetOperationDetectionDateTime ();

      var equivalence = Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByHint (this, range1, range2);
      if ((equivalence != DynamicTimeEquivalence.Pending)
        || (0 != Bound.Compare<DateTime> (range1.Upper, range2.Upper))) {
        return equivalence;
      }

      var firstStart = range1.Lower.Value <= range2.Lower.Value ? range1.Lower.Value : range2.Lower.Value;
      var lastStart = range1.Lower.Value <= range2.Lower.Value ? range2.Lower.Value : range1.Lower.Value;
      if (!operationDetectionDateTime.HasValue || (operationDetectionDateTime.Value <= lastStart)) {
        return DynamicTimeEquivalence.Pending;
      }

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("DynamicTimesSequence.SequenceEnd.AreEquivalent")) {
          var sequenceSlot = ModelDAOHelper.DAOFactory.SequenceSlotDAO
            .FindAllAtAndAfter (m_machineModule, lastStart, 1)
            .FirstOrDefault ();
          // Without any end, the detection date/time is not reliable enough:
          // it may be the current date/time, whichever the sequences that were really processed (OperationDetectionStatusNow)
          return (null != sequenceSlot?.Sequence)
            && sequenceSlot.EndDateTime.HasValue
            && sequenceSlot.DateTimeRange.ContainsElement (firstStart)
            && sequenceSlot.DateTimeRange.ContainsElement (lastStart)
            ? DynamicTimeEquivalence.Yes
            : DynamicTimeEquivalence.Pending;
        }
      }
    }

    public TimeSpan GetCacheTimeout (IDynamicTimeResponse data)
    {
      if (data.Final.HasValue || data.NoData) {
        return CacheTimeOut.Permanent.GetTimeSpan ();
      }
      else {
        return CacheTimeOut.CurrentShort.GetTimeSpan ();
      }
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="parameter">Machine module id</param>
    /// <returns></returns>
    public bool Initialize (IMachine machine, string parameter)
    {
      Debug.Assert (null != machine);

      this.Machine = machine;

      LogManager.GetLogger (typeof (SequenceEnd).FullName + "." + machine.Id);

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        if (string.IsNullOrEmpty (parameter)) { // Consider the main machine module
          var monitoredMachine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
            .FindByIdWithMachineModules (machine.Id);
          if (null == monitoredMachine) {
            if (log.IsErrorEnabled) {
              log.Error ($"Initialize: machine id {machine.Id} is not monitored");
            }
            return false;
          }
          m_machineModule = monitoredMachine.MainMachineModule;
          if (null == m_machineModule) {
            if (log.IsErrorEnabled) {
              log.Error ($"Initialize: no main machine module for machine {machine.Id}");
            }
            return false;
          }
        }
        else {
          int machineModuleId;
          if (!int.TryParse (parameter, out machineModuleId)) {
            if (log.IsErrorEnabled) {
              log.Error ($"Initialize: the parameter {parameter} is not an integer, so not a machine module id");
            }
            return false;
          }
          m_machineModule = ModelDAOHelper.DAOFactory.MachineModuleDAO
            .FindById (machineModuleId);
          if (null == m_machineModule) {
            if (log.IsErrorEnabled) {
              log.Error ($"Initialize: no machine module with id {machineModuleId}");
            }
            return false;
          }
        }
      }

      Debug.Assert (null != m_machineModule);

      return true;
    }
  }
}
