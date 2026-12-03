// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Threading.Tasks;
using Lemoine.Collections;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;

namespace Lemoine.Plugins.UnitTests
{
  /// <summary>
  /// Unit tests of the cycle counter extensions (DefaultCycleCounter, OperationSlotByMachineShift)
  /// and of OperationCycleProperties, for the data that are kept from one request to another.
  ///
  /// The instance of a cycle counter extension is cached and shared by all the requests of a machine.
  /// If it keeps an entity with a proxy that is not initialized, a later request initializes it
  /// with the session of a previous request, which may be closed (LazyInitializationException)
  /// or used by another request at the same time (the database connection may be lost).
  ///
  /// The end of the session of the previous request is simulated with ISession.Clear (),
  /// which detaches the proxies from the session (same exception as with a closed session)
  /// </summary>
  public class CycleCounter_UnitTest
    : Lemoine.UnitTests.WithSecondTimeStamp
  {
    static readonly ILog log = LogManager.GetLogger (typeof (CycleCounter_UnitTest).FullName);

    static readonly double HOUR = 3600.0;

    /// <summary>
    /// Constructor
    /// </summary>
    public CycleCounter_UnitTest ()
      : base (new DateTime (2016, 04, 01, 00, 00, 00, DateTimeKind.Utc))
    { }

    /// <summary>
    /// Simulate the end of the session that loaded the data:
    /// all the entities and proxies are detached from the session
    /// </summary>
    static void DetachAll ()
    {
      ModelDAOHelper.DAOFactory.FlushData ();
      NHibernateHelper.GetCurrentSession ().Clear ();
    }

    (IMonitoredMachine machine, IOperation operation1, IOperation operation2) GetReferenceData ()
    {
      var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
        .FindById (1);
      Assert.That (machine, Is.Not.Null);
      var operation1 = ModelDAOHelper.DAOFactory.OperationDAO
        .FindById (1);
      Assert.That (operation1, Is.Not.Null);
      var operation2 = ModelDAOHelper.DAOFactory.OperationDAO
        .FindById (2);
      Assert.That (operation2, Is.Not.Null);
      return (machine, operation1, operation2);
    }

    IOperationSlot CreateOperationSlot (IMachine machine, IOperation operation, UtcDateTimeRange range)
    {
      var operationSlot = ModelDAOHelper.ModelFactory
        .CreateOperationSlot (machine, operation, null, null, null, null, null, null, range);
      ModelDAOHelper.DAOFactory.OperationSlotDAO.MakePersistent (operationSlot);
      return operationSlot;
    }

    void CreateFullCycle (IMachine machine, IOperationSlot operationSlot, double begin, double end)
    {
      var operationCycle = ModelDAOHelper.ModelFactory.CreateOperationCycle (machine);
      operationCycle.SetRealBegin (T (begin));
      operationCycle.SetRealEnd (T (end));
      operationCycle.Full = true;
      operationCycle.OperationSlot = operationSlot;
      ModelDAOHelper.DAOFactory.OperationCycleDAO.MakePersistent (operationCycle);
    }

    /// <summary>
    /// DefaultCycleCounter: the operation cycles that are pre-loaded in a first request
    /// are used in a second request, after the session of the first request ended
    /// </summary>
    [Test]
    public async Task DefaultCycleCounter_PreLoadUsedAfterSessionEnd ()
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var (machine, operation1, operation2) = GetReferenceData ();
          var operationSlot1 = CreateOperationSlot (machine, operation1, R (0, 100));
          CreateFullCycle (machine, operationSlot1, 0, 10);
          CreateFullCycle (machine, operationSlot1, 10, 20);
          var operationSlot2 = CreateOperationSlot (machine, operation2, R (100, 200));
          CreateFullCycle (machine, operationSlot2, 100, 110);
          CreateFullCycle (machine, operationSlot2, 110, 120);
          CreateFullCycle (machine, operationSlot2, 120, 130);
          DetachAll ();

          var extension = new Lemoine.Plugin.DefaultCycleCounter.CycleCounterExtension ();
          extension.Initialize (machine);
          var preLoadRange = R (0, 200);

          // First request: pre-load [0,200), get the cycles of the first operation slot only
          var values1 = (await extension.GetNumberOfCyclesAsync (R (0, 100), preLoadRange)).ToList ();
          Assert.That (values1, Has.Count.EqualTo (1));
          Assert.Multiple (() => {
            Assert.That (((IDataWithId)values1[0].Operation).Id, Is.EqualTo (1));
            Assert.That (values1[0].TotalCycles, Is.EqualTo (2));
          });

          // End of the session of the first request
          DetachAll ();

          // Second request: use the pre-loaded data for the second operation slot
          var values2 = (await extension.GetNumberOfCyclesAsync (R (100, 200), preLoadRange)).ToList ();
          Assert.That (values2, Has.Count.EqualTo (1));
          Assert.Multiple (() => {
            Assert.That (((IDataWithId)values2[0].Operation).Id, Is.EqualTo (2));
            Assert.That (values2[0].TotalCycles, Is.EqualTo (3));
            Assert.That (ModelDAOHelper.DAOFactory.IsInitialized (values2[0].Operation), Is.True);
          });
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// DefaultCycleCounter: the operation of a returned value (kept in the business cache)
    /// can be read after the end of the session
    /// </summary>
    [Test]
    public async Task DefaultCycleCounter_OperationInitializedInResult ()
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var (machine, operation1, _) = GetReferenceData ();
          var operationSlot1 = CreateOperationSlot (machine, operation1, R (0, 100));
          CreateFullCycle (machine, operationSlot1, 0, 10);
          DetachAll ();

          var extension = new Lemoine.Plugin.DefaultCycleCounter.CycleCounterExtension ();
          extension.Initialize (machine);
          var values = (await extension.GetNumberOfCyclesAsync (R (0, 100))).ToList ();
          DetachAll ();

          Assert.That (values, Has.Count.EqualTo (1));
          Assert.That (ModelDAOHelper.DAOFactory.IsInitialized (values[0].Operation), Is.True);
          Assert.DoesNotThrow (() => _ = values[0].Operation.MachiningDuration);
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// OperationSlotByMachineShift: the operation slots that are pre-loaded in a first request
    /// are used in a second request, after the session of the first request ended
    /// </summary>
    [Test]
    public async Task OperationSlotByMachineShift_PreLoadUsedAfterSessionEnd ()
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var (machine, operation1, operation2) = GetReferenceData ();
          // Operation slots of 8 hours (the minimum shift duration is 6 hours by default)
          CreateOperationSlot (machine, operation1, R (0, 8 * HOUR));
          CreateOperationSlot (machine, operation2, R (8 * HOUR, 16 * HOUR));
          DetachAll ();

          var extension = new Lemoine.Plugin.OperationSlotByMachineShift.CycleCounterExtension ();
          extension.Initialize (machine);
          var preLoadRange = R (0, 16 * HOUR);

          // First request: pre-load [0,16h), get the first operation slot only
          var values1 = (await extension.GetNumberOfCyclesAsync (R (0, 8 * HOUR), preLoadRange)).ToList ();
          Assert.That (values1, Has.Count.EqualTo (1));
          Assert.That (((IDataWithId)values1[0].Operation).Id, Is.EqualTo (1));

          // End of the session of the first request
          DetachAll ();

          // Second request: use the pre-loaded data for the second operation slot
          var values2 = (await extension.GetNumberOfCyclesAsync (R (8 * HOUR, 16 * HOUR), preLoadRange)).ToList ();
          Assert.That (values2, Has.Count.EqualTo (1));
          Assert.Multiple (() => {
            Assert.That (((IDataWithId)values2[0].Operation).Id, Is.EqualTo (2));
            Assert.That (ModelDAOHelper.DAOFactory.IsInitialized (values2[0].Operation), Is.True);
          });
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// OperationCycleProperties with an operation proxy that is not initialized
    /// and whose session ended (for example an operation of a cached cycle counter value)
    /// </summary>
    [Test]
    public void OperationCycleProperties_OperationProxyOfEndedSession ()
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var (machine, operation1, _) = GetReferenceData ();
          var operationSlot = CreateOperationSlot (machine, operation1, R (0, 100));
          var operationSlotId = operationSlot.Id;
          DetachAll ();

          // Get an operation proxy that is not initialized
          var reloadedOperationSlot = ModelDAOHelper.DAOFactory.OperationSlotDAO
            .FindById (operationSlotId, machine);
          var operationProxy = reloadedOperationSlot.Operation;
          Assert.That (ModelDAOHelper.DAOFactory.IsInitialized (operationProxy), Is.False);
          DetachAll ();

          var request = new Lemoine.Business.Operation.OperationCycleProperties (machine, operationProxy);
          Lemoine.Business.Operation.OperationCyclePropertiesResponse response = null;
          Assert.DoesNotThrow (() => response = request.Get ());
          Assert.That (response.NbPiecesByCycle, Is.GreaterThanOrEqualTo (1));
        }
        finally {
          transaction.Rollback ();
        }
      }
    }
  }
}
