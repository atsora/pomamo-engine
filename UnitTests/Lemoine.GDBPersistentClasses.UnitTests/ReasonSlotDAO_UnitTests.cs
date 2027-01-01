// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;

using System.Collections.Generic;
using System.Linq;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using Lemoine.Core.Log;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// Unit tests for the class ReasonSlotDAO.
  /// </summary>
  [TestFixture]
  public class ReasonSlotDAO_UnitTest
    : Lemoine.UnitTests.WithDayTimeStamp
  {
    static readonly ILog log = LogManager.GetLogger (typeof (MachineStateTemplateSlot_UnitTest).FullName);

    public ReasonSlotDAO_UnitTest ()
      : base (new DateTime (2011, 01, 31, 05, 00, 00, DateTimeKind.Utc))
    { }

    /// <summary>
    /// 
    /// </summary>
    [Test]
    public void TestFindById ()
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
            .FindById (2);
          {
            var reasonSlot = ModelDAOHelper.DAOFactory.ReasonSlotDAO
              .FindById (240450, machine);
            Assert.That (reasonSlot, Is.Not.Null);
          }
          {
            var reasonSlot = ModelDAOHelper.DAOFactory.ReasonSlotDAO
              .FindById (240450, machine);
            Assert.That (reasonSlot, Is.Not.Null);
          }
          {
            var reasonSlot = ModelDAOHelper.DAOFactory.ReasonSlotDAO
              .FindById (99999999, machine);
            Assert.That (reasonSlot, Is.Null);
          }
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// A reason slot is stored in the partition of its machine,
    /// and a reason that is used by a reason slot can't be deleted (migration 2010)
    /// </summary>
    [Test]
    public void TestNativePartition ()
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          var nhibernateSession = NHibernateHelper.GetCurrentSession ();
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          var reasonSlot = ModelDAOHelper.DAOFactory.ReasonSlotDAO.FindById (240450, machine);
          var partitionRows = nhibernateSession
            .CreateSQLQuery ("SELECT CAST(count(*) AS integer) FROM pgfkpart.reasonslot_p2 WHERE reasonslotid = 240450")
            .UniqueResult<int> ();
          Assert.That (partitionRows, Is.EqualTo (1));

          Assert.That (() => nhibernateSession
            .CreateSQLQuery ("DELETE FROM reason WHERE reasonid = :id")
            .SetInt32 ("id", reasonSlot.Reason.Id)
            .ExecuteUpdate (), Throws.Exception);
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// Test FindOverlapsRangeDescending
    /// </summary>
    [Test]
    public void TestOverlapsRangeDescending ()
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          Lemoine.Info.ConfigSet.ForceValue ("Database.SlotDAO.FindOverlapsRangeStep.LowerLimit",
                                             new LowerBound<DateTime> (null));

          // Reference data
          IMonitoredMachine machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
            .FindById (5);

          var slots0 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRange (machine, R (-30, 0)).Reverse ().ToList ();
          var slots1 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRangeDescending (machine, R (-30, 0), TimeSpan.FromDays (5.5)).ToList ();
          var slots2 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRangeDescending (machine, R (-30, 0), TimeSpan.FromDays (1)).ToList ();

          Assert.Multiple (() => {
            Assert.That (slots1, Has.Count.EqualTo (slots0.Count));
            Assert.That (slots2, Has.Count.EqualTo (slots0.Count));
          });
          for (int i = 0; i < slots0.Count; ++i) {
            Assert.Multiple (() => {
              Assert.That (slots1[i].Id, Is.EqualTo (slots0[i].Id));
              Assert.That (slots2[i].Id, Is.EqualTo (slots0[i].Id));
            });
          }
        }
        finally {
          transaction.Rollback ();
          Lemoine.Info.ConfigSet.ResetForceValues ();
        }
      }
    }

    /// <summary>
    /// Test FindOverlapsRangeDescending
    /// </summary>
    [Test]
    public void TestOverlapsRangeAscending ()
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          Lemoine.Info.ConfigSet.ForceValue ("Database.SlotDAO.FindOverlapsRangeStep.LowerLimit",
                                             new LowerBound<DateTime> (null));

          // Reference data
          IMonitoredMachine machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO
            .FindById (5);

          var slots0 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRange (machine, R (-30, 0)).ToList ();
          var slots1 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRangeAscending (machine, R (-30, 0), TimeSpan.FromDays (5.5)).ToList ();
          var slots2 = ModelDAOHelper.DAOFactory.ReasonSlotDAO
            .FindOverlapsRangeAscending (machine, R (-30, 0), TimeSpan.FromDays (1)).ToList ();

          Assert.Multiple (() => {
            Assert.That (slots1, Has.Count.EqualTo (slots0.Count));
            Assert.That (slots2, Has.Count.EqualTo (slots0.Count));
          });
          for (int i = 0; i < slots0.Count; ++i) {
            Assert.Multiple (() => {
              Assert.That (slots1[i].Id, Is.EqualTo (slots0[i].Id));
              Assert.That (slots2[i].Id, Is.EqualTo (slots0[i].Id));
            });
          }
        }
        finally {
          transaction.Rollback ();
          Lemoine.Info.ConfigSet.ResetForceValues ();
        }
      }
    }
  }
}
