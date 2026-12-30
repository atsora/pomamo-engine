// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Lemoine.Business;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.Plugin.MaintenanceAction;
using NUnit.Framework;

namespace Lemoine.Plugins.UnitTests
{
  /// <summary>
  /// Unit tests for the class MaintenanceActionEstimatedDateTime
  /// </summary>
  public class MaintenanceActionEstimatedDateTime_UnitTest
    : Lemoine.UnitTests.WithHourTimeStamp
  {
    /// <summary>
    /// Constructor
    /// </summary>
    public MaintenanceActionEstimatedDateTime_UnitTest ()
      : base (new DateTime (2016, 04, 01, 00, 00, 00, DateTimeKind.Utc))
    { }

    /// <summary>
    /// Maintenance action that was created a long time ago
    /// </summary>
    class OldMaintenanceAction : Lemoine.Plugin.MaintenanceAction.MaintenanceAction
    {
      public OldMaintenanceAction (IMachine machine, DateTime creationDateTime)
        : base (machine, "Test", MaintenanceActionType.Preventive)
      {
        this.CreationDateTime = creationDateTime;
      }

      public override DateTime CreationDateTime { get; }
    }

    /// <summary>
    /// Service that returns a fixed elapsed machining duration
    /// </summary>
    class ElapsedMachiningDurationService : Lemoine.Business.IService
    {
      readonly TimeSpan m_elapsed;

      public ElapsedMachiningDurationService (TimeSpan elapsed)
      {
        m_elapsed = elapsed;
      }

      public T Get<T> (IRequest<T> request) =>
        request is Lemoine.Business.MachineMode.RunningDuration
        ? (T)(object)m_elapsed
        : throw new NotImplementedException ($"Unexpected request {request.GetType ()}");

      public Task<T> GetAsync<T> (IRequest<T> request) => Task.FromResult (Get (request));

      public CacheValue<T> GetCacheData<T> (IRequest<T> request) => null;
    }

    /// <summary>
    /// The machining duration is exceeded: the estimated date/time is the date/time when it was reached.
    ///
    /// The machine runs in hours 0-2 and 3-4, it is inactive in hours 2-3 and 4-5,
    /// and the elapsed machining duration is 3 hours
    /// </summary>
    /// <param name="remainingHours">remaining machining duration at creation, or machining frequency</param>
    /// <param name="expectedHour">hour when it was reached</param>
    [TestCase (2.5, 3.5)] // Inside the last running period
    [TestCase (2.0, 3.0)] // Exactly at the start of the last running period
    [TestCase (1.0, 1.0)] // Inside the previous running period, the inactive periods are ignored
    public void TestExceededMachiningDuration (double remainingHours, double expectedHour)
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          var inactive = ModelDAOHelper.DAOFactory.MachineModeDAO.FindById ((int)MachineModeId.Inactive);
          var active = ModelDAOHelper.DAOFactory.MachineModeDAO.FindById ((int)MachineModeId.Active);
          AddReasonSlot (machine, R (0, 2), active);
          AddReasonSlot (machine, R (2, 3), inactive);
          AddReasonSlot (machine, R (3, 4), active);
          AddReasonSlot (machine, R (4, 5), inactive);
          ModelDAOHelper.DAOFactory.Flush ();

          var duration = TimeSpan.FromHours (remainingHours);
          var withRemaining = new OldMaintenanceAction (machine, T (0)) {
            RemainingMachiningDuration = duration
          };
          var withFrequency = new OldMaintenanceAction (machine, T (0)) {
            StandardMachiningFrequency = duration
          };

          ServiceProvider.SetCustomService (new ElapsedMachiningDurationService (TimeSpan.FromHours (3)));
          try {
            Assert.Multiple (() => {
              Assert.That (new MaintenanceActionEstimatedDateTime (withRemaining).Get (), Is.EqualTo (T (expectedHour)));
              Assert.That (new MaintenanceActionEstimatedDateTime (withFrequency).Get (), Is.EqualTo (T (expectedHour)));
            });
          }
          finally {
            ServiceProvider.RemoveCustomService ();
          }
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    static void AddReasonSlot (IMachine machine, UtcDateTimeRange range, IMachineMode machineMode)
    {
      var reasonSlot = ModelDAOHelper.ModelFactory.CreateReasonSlot (machine, range);
      reasonSlot.MachineMode = machineMode;
      reasonSlot.MachineObservationState = ModelDAOHelper.DAOFactory.MachineObservationStateDAO
        .FindById ((int)MachineObservationStateId.Attended);
      ((Lemoine.GDBPersistentClasses.ReasonSlot)reasonSlot).Consolidate (null, null);
      ModelDAOHelper.DAOFactory.ReasonSlotDAO.MakePersistent (reasonSlot);
    }
  }
}
