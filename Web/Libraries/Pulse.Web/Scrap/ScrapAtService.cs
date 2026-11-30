// Copyright (C) 2025 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Lemoine.Core.Cache;
using Lemoine.Info;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Responses;
using Lemoine.Web;
using System.Threading.Tasks;

namespace Pulse.Web.Scrap
{
  /// <summary>
  /// Description of ReasonOnlySlotsService
  /// </summary>
  public class ScrapAtService
    : GenericCachedService<ScrapAtRequestDTO>
  {
    static readonly ILog log = LogManager.GetLogger (typeof (ScrapAtService).FullName);

    /// <summary>
    /// 
    /// </summary>
    public ScrapAtService ()
      : base (Lemoine.Core.Cache.CacheTimeOut.PastLong)
    {
    }

    DateTime ParseDateTime (string s)
    {
      var bound = ConvertDTO.IsoStringToDateTimeUtc (s);
      Debug.Assert (bound.HasValue);
      return bound.Value;
    }

    static bool IsRecent (DateTime at) => DateTime.UtcNow.AddHours (-12) <= at;

    /// <summary>
    /// Get the cache time out
    /// </summary>
    /// <param name="url"></param>
    /// <param name="request"></param>
    /// <returns></returns>
    protected override TimeSpan GetCacheTimeOut (string url, ScrapAtRequestDTO request)
    {
      // A recent period may still change (cycles, current operation slot)
      var cacheTimeSpan = (string.IsNullOrEmpty (request.At) || IsRecent (ParseDateTime (request.At)))
        ? CacheTimeOut.CurrentShort.GetTimeSpan ()
        : CacheTimeOut.PastLong.GetTimeSpan ();
      if (log.IsDebugEnabled) {
        log.Debug ($"GetCacheTimeOut: cacheTimeSpan is {cacheTimeSpan} for url={url}");
      }
      return cacheTimeSpan;
    }

    /// <summary>
    /// Response to GET request (no cache)
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public override async Task<object> Get (ScrapAtRequestDTO request)
    {
      try {
        DateTime at = string.IsNullOrEmpty (request.At) ? DateTime.UtcNow : ParseDateTime (request.At);

        using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
          int machineId = request.MachineId;
          IMonitoredMachine machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
            .FindById (machineId);
          if (null == machine) {
            log.Error ($"Get: unknown machine with ID {machineId}");
            return new ErrorDTO ("No machine with the specified ID",
                                 ErrorStatus.WrongRequestParameter);
          }

          return await GetAsync (machine, at, string.IsNullOrEmpty (request.At));
        }
      }
      catch (Exception ex) {
        log.Error ("Get: exception", ex);
        throw;
      }
    }

    /// <summary>
    /// Get the period to classify at a date/time:
    /// <item>the latest version of the scrap report that contains it, if any, with its own range:
    /// the dates of a report never change, an update creates a new report with the same range</item>
    /// <item>else the period after the previous report (or from the start of the operation slot),
    /// until the end of the last completed cycle (current: the latest cycles)</item>
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="at">date/time of the period (now if current)</param>
    /// <param name="current">no date/time in the request: period of the latest cycles</param>
    /// <returns></returns>
    async Task<object> GetAsync (IMonitoredMachine machine, DateTime at, bool current)
    {
      var response = new ScrapAtResponseDTO ();
      if (current) {
        response.Current = true;
      }

      var operationSlotDateTime = at;
      var recent = current || IsRecent (at);
      // The operation slot that contains this date/time is the current one:
      // the last operation slot before the operation detection date/time
      var currentOperationSlotDateTime = DateTime.UtcNow;
      var operationDetectionStatusRequest = new Lemoine.Business.Operation.OperationDetectionStatus (machine);
      var operationDetectionStatus = await Lemoine.Business.ServiceProvider.GetAsync (operationDetectionStatusRequest);
      if (operationDetectionStatus.HasValue) {
        currentOperationSlotDateTime = operationDetectionStatus.Value.AddSeconds (-1);
      }
      else {
        log.Error ($"GetAsync: operation detection status can't be retrieved");
      }
      // The cycles after the operation or cycle detection date/time may still change
      DateTime? detectionLimit = null;
      if (recent) {
        if (operationDetectionStatus.HasValue) {
          detectionLimit = operationDetectionStatus.Value;
          if (operationDetectionStatus.Value < at) {
            if (log.IsDebugEnabled) {
              log.Debug ($"GetAsync: operationDetectionStatus {operationDetectionStatus.Value} before at={at}");
            }
            operationSlotDateTime = operationDetectionStatus.Value.AddSeconds (-1);
          }
        }
        var cycleDetectionStatusRequest = new Lemoine.Business.Operation.CycleDetectionStatus (machine);
        var cycleDetectionStatus = await Lemoine.Business.ServiceProvider.GetAsync (cycleDetectionStatusRequest);
        if (cycleDetectionStatus.HasValue) {
          if (!detectionLimit.HasValue || (cycleDetectionStatus.Value < detectionLimit.Value)) {
            detectionLimit = cycleDetectionStatus.Value;
          }
        }
        else {
          log.Error ($"GetAsync: cycle detection status can't be retrieved");
        }
      }
      response.At = ConvertDTO.DateTimeUtcToIsoString (operationSlotDateTime);

      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        using (var transaction = session.BeginReadOnlyTransaction ("Web.Scrap.ScrapAt")) {
          var operationSlot = await ModelDAOHelper.DAOFactory.OperationSlotDAO
            .FindAtAsync (machine, operationSlotDateTime);
          if ((operationSlot is null) || (operationSlot.Operation is null)) {
            // No operation: the period between the previous and the next operations, with no part,
            // so that the client can still display it and navigate from it
            if (log.IsDebugEnabled) {
              log.Debug ($"GetAsync: no operation at {operationSlotDateTime}");
            }
            SetNoOperationPeriod (response, machine, operationSlotDateTime, currentOperationSlotDateTime);
            return response;
          }
          bool currentOperationSlot = operationSlot.DateTimeRange.ContainsElement (currentOperationSlotDateTime);
          response.SetOperationSlot (operationSlot, currentOperationSlot);
          if (!operationSlot.DateTimeRange.Lower.HasValue) {
            // Not expected: the whole operation slot, with no part to declare
            log.Error ($"GetAsync: operation slot {operationSlot.DateTimeRange} with no start");
            response.Current = currentOperationSlot;
            SetEmptyPeriod (response, operationSlot.DateTimeRange);
            return response;
          }
          // Active reports only (not replaced by a newer version), bounded
          var existingReports = (await ModelDAOHelper.DAOFactory.ScrapReportDAO
            .FindOverlapsRangeAsync (machine, operationSlot.DateTimeRange))
            .Where (x => x.DateTimeRange.Lower.HasValue && x.DateTimeRange.Upper.HasValue)
            .ToList ();

          // A report that contains At (not for the current period, the period of the latest cycles):
          // its latest version, with its own range
          if (!current) {
            var matchingReport = existingReports
              .Where (x => x.DateTimeRange.ContainsElement (at))
              .OrderByDescending (x => x.Id)
              .FirstOrDefault ();
            if (matchingReport is not null) {
              response.Current = false;
              response.Range = matchingReport.DateTimeRange.ToString (ConvertDTO.DateTimeUtcToIsoString);
              response.ExtendedRange = response.Range;
              response.FullCycleCount = matchingReport.NbCycles;
              response.TotalCount = matchingReport.NbParts;
              response.ValidCount = matchingReport.NbValid;
              response.SetupCount = matchingReport.NbSetup;
              response.ScrapCount = matchingReport.NbScrap;
              response.FixableCount = matchingReport.NbFixable;
              response.UnclassifiedCount = matchingReport.NbParts
                - matchingReport.NbValid - matchingReport.NbSetup - matchingReport.NbScrap - matchingReport.NbFixable;
              response.ScrapReport = new ScrapReportDTO ();
              response.ScrapReport.Id = matchingReport.Id;
              response.ScrapReport.Reasons = matchingReport.Reasons
                .Select (x => new ScrapReasonDTO (x)).ToList ();
              return response;
            }
          }

          // New report: from the end of the previous report (excluded), or from the start of the operation slot
          var before = existingReports
            .Where (x => x.DateTimeRange.Upper.Value <= at)
            .OrderByDescending (x => x.DateTimeRange.Upper.Value)
            .ThenByDescending (x => x.Id)
            .FirstOrDefault ();
          var lower = before?.DateTimeRange.Upper.Value ?? operationSlot.DateTimeRange.Lower.Value;

          // ... until the start of the next report (not for the current period: no report in the future),
          // the end of the operation slot and the detection date/times
          DateTime? limit = null;
          void Restrict (DateTime? d)
          {
            if (d.HasValue && (!limit.HasValue || (d.Value < limit.Value))) {
              limit = d.Value;
            }
          }
          IScrapReport after = null;
          if (!current) {
            after = existingReports
              .Where (x => at <= x.DateTimeRange.Lower.Value)
              .OrderBy (x => x.DateTimeRange.Lower.Value)
              .FirstOrDefault ();
            Restrict (after?.DateTimeRange.Lower.Value);
          }
          var operationSlotUpper = operationSlot.DateTimeRange.Upper.NullableValue;
          Restrict (operationSlotUpper);
          Restrict (detectionLimit);
          Restrict (DateTime.UtcNow);
          response.Current = (after is null) && currentOperationSlot;

          // ... more precisely until the end of the last completed cycle: a cycle in progress is for the next report
          var cycles = (lower < limit.Value)
            ? await ScrapReportCycles.FindAsync (machine, lower, limit.Value)
            : new List<IOperationCycle> ();
          if (!cycles.Any ()) {
            if (log.IsDebugEnabled) {
              log.Debug ($"GetAsync: no completed cycle to declare in ({lower},{limit}]");
            }
            // Nothing to declare. The extended range is for the display and the navigation,
            // open when the detection is not yet after the end of the previous report
            response.Range = "";
            response.ExtendedRange = (lower < limit.Value)
              ? new UtcDateTimeRange (lower, limit.Value, "(]").ToString (ConvertDTO.DateTimeUtcToIsoString)
              : new UtcDateTimeRange (lower, new UpperBound<DateTime> (null), "()").ToString (ConvertDTO.DateTimeUtcToIsoString);
            response.FullCycleCount = 0;
            response.TotalCount = 0;
            return response;
          }

          var lastCycleEnd = cycles.Last ().End.Value;
          var upper = ScrapReportCycles.CeilingToSecond (lastCycleEnd);
          // A report must be included in its operation slot, whose upper bound is excluded
          var reportRange = (operationSlotUpper.HasValue && (operationSlotUpper.Value <= upper))
            ? new UtcDateTimeRange (lower, operationSlotUpper.Value, "()")
            : new UtcDateTimeRange (lower, upper, "(]");
          response.ExtendedRange = reportRange.ToString (ConvertDTO.DateTimeUtcToIsoString);
          var firstCycle = cycles.First ();
          var cyclesLower = firstCycle.Begin.HasValue ? firstCycle.Begin.Value : firstCycle.DateTime;
          response.Range = new UtcDateTimeRange (cyclesLower, lastCycleEnd, "[]")
            .ToString (ConvertDTO.DateTimeUtcToIsoString);
          response.FullCycleCount = cycles.Count;
          response.TotalCount = ScrapReportCycles.GetNbParts (operationSlot.Operation, cycles);
          response.UnclassifiedCount = response.TotalCount;
          return response;
        }
      }
    }

    /// <summary>
    /// Set a period with no part to declare: no Range, the period in ExtendedRange
    /// </summary>
    /// <param name="response">not null</param>
    /// <param name="range">period</param>
    static void SetEmptyPeriod (ScrapAtResponseDTO response, UtcDateTimeRange range)
    {
      response.Range = "";
      response.ExtendedRange = range.ToString (ConvertDTO.DateTimeUtcToIsoString);
      response.FullCycleCount = 0;
      response.TotalCount = 0;
    }

    /// <summary>
    /// Set the period with no operation that contains a date/time:
    /// from the end of the previous operation (-oo if none) to the start of the next one (open if none, current period).
    /// OperationSlot is this period, with no operation.
    /// To be run in a session
    /// </summary>
    /// <param name="response">not null</param>
    /// <param name="machine">not null</param>
    /// <param name="dateTime">date/time with no operation</param>
    /// <param name="currentOperationSlotDateTime">date/time of the current operation slot</param>
    static void SetNoOperationPeriod (ScrapAtResponseDTO response, IMonitoredMachine machine, DateTime dateTime, DateTime currentOperationSlotDateTime)
    {
      var previous = ModelDAOHelper.DAOFactory.OperationSlotDAO
        .GetLastOperationNotNullBefore (machine, dateTime);
      DateTime? lower = null;
      if ((previous is not null) && previous.DateTimeRange.Upper.HasValue
        && (previous.DateTimeRange.Upper.Value <= dateTime)) {
        lower = previous.DateTimeRange.Upper.Value;
      }

      IOperationSlot next = null;
      var now = DateTime.UtcNow;
      if (dateTime < now) {
        next = ModelDAOHelper.DAOFactory.OperationSlotDAO
          .FindOverlapsRangeAscending (machine, new UtcDateTimeRange (dateTime, now, "(]"), TimeSpan.FromDays (7))
          .FirstOrDefault (s => (s.Operation is not null) && s.DateTimeRange.Lower.HasValue && (dateTime < s.DateTimeRange.Lower.Value));
      }
      DateTime? upper = next?.DateTimeRange.Lower.Value;

      var range = new UtcDateTimeRange (new LowerBound<DateTime> (lower), new UpperBound<DateTime> (upper),
        lower.HasValue ? "[)" : "()");
      var current = next is null;
      response.Current = current;
      response.OperationSlot = new ScrapAtOperationSlotDTO {
        Current = current || range.ContainsElement (currentOperationSlotDateTime),
        Range = range.ToString (ConvertDTO.DateTimeUtcToIsoString),
      };
      SetEmptyPeriod (response, range);
    }
  }
}
