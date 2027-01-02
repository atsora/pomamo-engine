// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// Life cycle of the native partitions with the machines (migrations 2007 and 2008)
  ///
  /// The tables testpartitionslot and testpartitioncycle, that references the first one, are created by the test.
  /// Everything is made in a transaction that is rolled back
  /// </summary>
  [TestFixture]
  public class NativePartition_UnitTest
  {
    static readonly ILog log = LogManager.GetLogger (typeof (NativePartition_UnitTest).FullName);

    string previousDSNName;

    [OneTimeSetUp]
    public void Init ()
    {
      previousDSNName = System.Environment.GetEnvironmentVariable ("DefaultDSNName");
      System.Environment.SetEnvironmentVariable ("DefaultDSNName", Lemoine.Info.Constants.DEFAULT_DSN_UNIT_TEST_NAME);
      ModelDAOHelper.ModelFactory = new GDBPersistentClassFactory ();
    }

    [OneTimeTearDown]
    public void Dispose ()
    {
      if (previousDSNName != null) {
        System.Environment.SetEnvironmentVariable ("DefaultDSNName", previousDSNName);
      }
    }

    /// <summary>
    /// The partitions of a new machine are created with it
    /// </summary>
    [Test]
    public void TestNewMachine ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionNew");

        Assert.Multiple (() => {
          Assert.That (IsPartition ("testpartitionslot", machine.Id), Is.True);
          Assert.That (IsPartition ("testpartitioncycle", machine.Id), Is.True);
        });

        Execute ($"INSERT INTO public.testpartitionslot (machineid) VALUES ({machine.Id})");
        Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.testpartitionslot_p{machine.Id}"), Is.EqualTo (1));
      });
    }

    /// <summary>
    /// The partitions are dropped with their data when the machine is deleted,
    /// in the right order when a table references another one or itself
    /// </summary>
    [Test]
    public void TestDeleteMachine ()
    {
      RunInRolledBackTransaction (() => {
        var other = CreateMachine ("TestNativePartitionOther");
        var machine = CreateMachine ("TestNativePartitionDelete");
        foreach (var id in new int[] { other.Id, machine.Id }) {
          Execute ($@"
WITH s AS (INSERT INTO public.testpartitionslot (machineid) VALUES ({id}) RETURNING slotid),
     c AS (SELECT nextval ('public.testpartitioncycle_cycleid_seq') AS cycleid)
INSERT INTO public.testpartitioncycle (cycleid, machineid, slotid, parentid)
SELECT c.cycleid, {id}, s.slotid, c.cycleid FROM s, c");
        }

        Execute ($"DELETE FROM public.machine WHERE machineid = {machine.Id}");

        Assert.Multiple (() => {
          Assert.That (IsPartition ("testpartitionslot", machine.Id), Is.False);
          Assert.That (IsPartition ("testpartitioncycle", machine.Id), Is.False);
          Assert.That (ScalarString ($"SELECT to_regclass ('pgfkpart.testpartitionslot_p{machine.Id}')::text"), Is.Null);
          Assert.That (ScalarLong ("SELECT count (*) FROM public.testpartitionslot"), Is.EqualTo (1));
          Assert.That (ScalarLong ($"SELECT count (*) FROM public.testpartitioncycle WHERE machineid = {other.Id}"), Is.EqualTo (1));
        });
      });
    }

    /// <summary>
    /// The missing partitions are created once, and the partitions without any machine are dropped
    /// </summary>
    [Test]
    public void TestCompleteAndDropOrphans ()
    {
      RunInRolledBackTransaction (() => {
        var machines = ScalarLong ("SELECT count (*) FROM public.machine");
        Assert.That (machines, Is.GreaterThan (0));

        Execute ("SELECT public.nativepartitioncomplete ()");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ("SELECT count (*) FROM public.nativepartitions WHERE tablename = 'testpartitionslot'"), Is.EqualTo (machines));
          Assert.That (ScalarLong ("SELECT public.nativepartitioncomplete ()"), Is.EqualTo (0));
          Assert.That (ScalarLong ("SELECT public.nativepartitiondroporphans ()"), Is.EqualTo (0));
        });

        var orphanId = 1 + ScalarLong ("SELECT max (machineid) FROM public.machine");
        Execute ($"SELECT public.nativepartitioncreate ('public.testpartitionslot', {orphanId})");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ("SELECT public.nativepartitiondroporphans ()"), Is.EqualTo (1));
          Assert.That (IsPartition ("testpartitionslot", orphanId), Is.False);
          Assert.That (ScalarLong ("SELECT count (*) FROM public.nativepartitions WHERE tablename = 'testpartitionslot'"), Is.EqualTo (machines));
        });
      });
    }

    /// <summary>
    /// Tables of the migration 2008: a cycle and its operation slot are in the partitions of their machine,
    /// a cycle can't reference the operation slot of another machine,
    /// the deletion of the operation slot only resets the reference, the deletion of the machine drops the partitions
    /// </summary>
    [Test]
    public void TestOperationSlotCycle ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionCycle");
        var other = CreateMachine ("TestNativePartitionCycleOther");
        Execute ($@"
WITH s AS (
  INSERT INTO operationslot (machineid, operationslotdatetimerange, operationslotdayrange)
  VALUES ({machine.Id}, '[2091-05-07 10:00,2091-05-07 11:00)', '[2091-05-07,2091-05-08)') RETURNING operationslotid)
INSERT INTO operationcycle (machineid, operationcyclebegin, operationcyclestatus, operationslotid)
SELECT {machine.Id}, '2091-05-07 10:00', 0, operationslotid FROM s");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.operationslot_p{machine.Id}"), Is.EqualTo (1));
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.operationcycle_p{machine.Id} WHERE operationslotid IS NOT NULL"), Is.EqualTo (1));
        });

        Execute ("SAVEPOINT s");
        var ex = Assert.Catch (() => Execute ($@"
INSERT INTO operationcycle (machineid, operationcyclebegin, operationcyclestatus, operationslotid)
SELECT {other.Id}, '2091-05-07 10:00', 0, operationslotid FROM operationslot WHERE machineid = {machine.Id}"));
        Assert.That (ex.ToString (), Does.Contain ("fk_operationcycle_operationslot"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        Execute ($"DELETE FROM operationslot WHERE machineid = {machine.Id}");
        Assert.That (ScalarLong ($"SELECT count (*) FROM operationcycle WHERE machineid = {machine.Id} AND operationslotid IS NULL"), Is.EqualTo (1));

        Execute ($"DELETE FROM machine WHERE machineid = {machine.Id}");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("operationslot", machine.Id), Is.False);
          Assert.That (IsPartition ("operationcycle", machine.Id), Is.False);
          Assert.That (IsPartition ("operationcycle", other.Id), Is.True);
        });
      });
    }

    /// <summary>
    /// An operation that is used by an operation slot can't be deleted, the other ones can
    /// </summary>
    [Test]
    public void TestDeleteOperation ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionOperation");
        Execute ("""
INSERT INTO operation (operationname, operationtypeid)
SELECT n, min (operationtypeid) FROM operationtype, unnest (ARRAY['TestNativePartitionUsed', 'TestNativePartitionNotUsed']) n GROUP BY n
""");
        Execute ($@"
INSERT INTO operationslot (machineid, operationslotdatetimerange, operationslotdayrange, operationid)
SELECT {machine.Id}, '[2091-05-07 10:00,2091-05-07 11:00)', '[2091-05-07,2091-05-08)', operationid
FROM operation WHERE operationname = 'TestNativePartitionUsed'");

        Execute ("SAVEPOINT s");
        var ex = Assert.Catch (() => Execute ("DELETE FROM operation WHERE operationname = 'TestNativePartitionUsed'"));
        Assert.That (ex.ToString (), Does.Contain ("fk_operationslot_operation"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        Execute ("DELETE FROM operation WHERE operationname = 'TestNativePartitionNotUsed'");
        Assert.That (ScalarLong ("SELECT count (*) FROM operation WHERE operationname LIKE 'TestNativePartition%'"), Is.EqualTo (1));
      });
    }

    /// <summary>
    /// A new machine gets its first observation state slot in its partition.
    /// The deletion of a user keeps the slot, a machine observation state that is used can't be deleted,
    /// and two slots of a machine can't overlap
    /// </summary>
    [Test]
    public void TestObservationStateSlot ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionObservation");
        var other = CreateMachine ("TestNativePartitionObservationOther");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.observationstateslot_p{machine.Id}"), Is.EqualTo (1));
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.observationstateslot_p{other.Id}"), Is.EqualTo (1));
        });

        Execute ("INSERT INTO usertable (username, userlogin) VALUES ('TestNativePartition', 'TestNativePartition')");
        Execute ($"UPDATE observationstateslot SET userid = (SELECT userid FROM usertable WHERE userlogin = 'TestNativePartition') WHERE machineid = {machine.Id}");
        Execute ("DELETE FROM usertable WHERE userlogin = 'TestNativePartition'");
        Assert.That (ScalarLong ($"SELECT count (*) FROM observationstateslot WHERE machineid = {machine.Id} AND userid IS NULL"), Is.EqualTo (1));

        Execute ("SAVEPOINT s");
        // Only used by the observation state slots
        Execute ("INSERT INTO machineobservationstate (machineobservationstatename, machineobservationstateuserrequired, machineobservationstateshiftrequired) VALUES ('TestNativePartition', FALSE, FALSE)");
        Execute ($"UPDATE observationstateslot SET machineobservationstateid = (SELECT machineobservationstateid FROM machineobservationstate WHERE machineobservationstatename = 'TestNativePartition') WHERE machineid = {machine.Id}");
        var ex = Assert.Catch (() => Execute ("DELETE FROM machineobservationstate WHERE machineobservationstatename = 'TestNativePartition'"));
        Assert.That (ex.ToString (), Does.Contain ("fk_observationstateslot_machineobservationstate"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        ex = Assert.Catch (() => Execute ($@"
INSERT INTO observationstateslot (machineid, observationstateslotdatetimerange, observationstateslotdayrange, machineobservationstateid)
VALUES ({machine.Id}, '[2091-05-07 10:00,2091-05-07 11:00)', '[2091-05-07,2091-05-08)', 2);
SET CONSTRAINTS ALL IMMEDIATE"));
        Assert.That (ex.ToString (), Does.Contain ("nooverlap").Or.Contain ("excl"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        Execute ($"DELETE FROM machine WHERE machineid = {machine.Id}");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("observationstateslot", machine.Id), Is.False);
          Assert.That (IsPartition ("observationstateslot", other.Id), Is.True);
        });
      });
    }

    /// <summary>
    /// The summaries are in the partitions of their machine, with a single summary by key,
    /// and a reason that is only used by a summary can't be deleted
    /// </summary>
    [Test]
    public void TestReasonSummary ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionSummary");
        Execute ("INSERT INTO reason (reasonname, reasongroupid) SELECT 'TestNativePartition', min (reasongroupid) FROM reasongroup");
        var insertRequest = $@"
INSERT INTO reasonsummary (machineid, reasonsummaryday, machineobservationstateid, reasonid, shiftid, reasonsummarytime)
SELECT {machine.Id}, '2091-05-07', 2, reasonid, (SELECT min (shiftid) FROM shift), 10 FROM reason WHERE reasonname = 'TestNativePartition'";
        Execute (insertRequest);
        Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.reasonsummary_p{machine.Id}"), Is.EqualTo (1));

        Execute ("SAVEPOINT s");
        var ex = Assert.Catch (() => Execute ("DELETE FROM reason WHERE reasonname = 'TestNativePartition'"));
        Assert.That (ex.ToString (), Does.Contain ("fk_reasonsummary_reason"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        ex = Assert.Catch (() => Execute ($"{insertRequest}; SET CONSTRAINTS ALL IMMEDIATE"));
        Assert.That (ex.ToString (), Does.Contain ("23505")); // unique_violation
        Execute ("ROLLBACK TO SAVEPOINT s");

        Execute ($"DELETE FROM machine WHERE machineid = {machine.Id}");
        Assert.That (IsPartition ("reasonsummary", machine.Id), Is.False);
      });
    }

    /// <summary>
    /// The tables by machine module are in the partitions of their machine module,
    /// the events by machine module are in eventall, and a field that is used by a CNC value can't be deleted
    /// </summary>
    [Test]
    public void TestMachineModule ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionModule");
        Execute ($"INSERT INTO machinemodule (machineid, machinemodulename) VALUES ({machine.Id}, 'TestNativePartitionModule')");
        var id = ScalarLong ($"SELECT machinemoduleid FROM machinemodule WHERE machineid = {machine.Id}");
        // The id column of machinemoduleanalysisstatus is the partition key
        Execute ($"INSERT INTO machinemoduleanalysisstatus (machinemoduleid) VALUES ({id})");
        Execute ($@"
INSERT INTO cncvalue (machinemoduleid, fieldid, cncvaluebegindatetime, cncvalueenddatetime)
SELECT {id}, min (fieldid), '2091-05-07', '2091-05-08' FROM field");
        Execute ($@"
INSERT INTO eventmachinemodulegeneric (eventlevelid, eventdatetime, eventtype, eventdata, machineid, machinemoduleid)
SELECT min (eventlevelid), '2091-05-07', 'TestNativePartition', '[]', {machine.Id}, {id} FROM eventlevel");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.machinemoduleanalysisstatus_p{id}"), Is.EqualTo (1));
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.cncvalue_p{id}"), Is.EqualTo (1));
          Assert.That (ScalarString ("SELECT eventtable::text FROM eventall WHERE eventtype = 'TestNativePartition'"),
            Is.EqualTo ("eventmachinemodulegeneric"));
        });

        Execute ("SAVEPOINT s");
        var ex = Assert.Catch (() => Execute ("DELETE FROM field WHERE fieldid = (SELECT min (fieldid) FROM field)"));
        Assert.That (ex.ToString (), Does.Contain ("fk_cncvalue_field"));
        Execute ("ROLLBACK TO SAVEPOINT s");

        Execute ($"DELETE FROM machine WHERE machineid = {machine.Id}");
        Assert.That (IsPartition ("cncvalue", id), Is.False);
      });
    }

    /// <summary>
    /// The facts and the events by machine are in the partitions of their machine,
    /// two machines can have the same auto-reason state key,
    /// and the quantities of a work order line are in the partition of its line
    /// </summary>
    [Test]
    public void TestMachineAndLine ()
    {
      RunInRolledBackTransaction (() => {
        var machine1 = CreateMachine ("TestNativePartitionFact1");
        var machine2 = CreateMachine ("TestNativePartitionFact2");
        foreach (var id in new[] { machine1.Id, machine2.Id }) {
          Execute ($"INSERT INTO autoreasonstate (machineid, autoreasonstatekey, autoreasonstatevalue) VALUES ({id}, 'TestNativePartition', '')");
        }
        Execute ($@"
INSERT INTO fact (machineid, factbegindatetime, factenddatetime, machinemodeid)
SELECT {machine1.Id}, '2091-05-07', '2091-05-08', min (machinemodeid) FROM machinemode");
        Execute ($@"
INSERT INTO eventmachinegeneric (eventlevelid, eventdatetime, eventtype, eventdata, machineid)
SELECT min (eventlevelid), '2091-05-07', 'TestNativePartition', '[]', {machine1.Id} FROM eventlevel");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ($"SELECT count (*) FROM pgfkpart.fact_p{machine1.Id}"), Is.EqualTo (1));
          Assert.That (ScalarString ("SELECT eventtable::text FROM eventall WHERE eventtype = 'TestNativePartition'"),
            Is.EqualTo ("eventmachinegeneric"));
        });
        Execute ($"DELETE FROM machine WHERE machineid = {machine1.Id}");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("fact", machine1.Id), Is.False);
          Assert.That (IsPartition ("fact", machine2.Id), Is.True);
        });

        Execute ("INSERT INTO linetable (linename) VALUES ('TestNativePartition')");
        var lineId = ScalarLong ("SELECT lineid FROM linetable WHERE linename = 'TestNativePartition'");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("workorderline", lineId), Is.True);
          Assert.That (IsPartition ("workorderlinequantity", lineId), Is.True);
        });
        Execute ($"DELETE FROM linetable WHERE lineid = {lineId}");
        Assert.That (IsPartition ("workorderline", lineId), Is.False);
      });
    }

    /// <summary>
    /// The foreign keys between the partitions of the machine modifications are created with a new machine,
    /// and the modifications are deleted with their details
    /// </summary>
    [Test]
    public void TestMachineModification ()
    {
      RunInRolledBackTransaction (() => {
        var machine = CreateMachine ("TestNativePartitionModification");
        var other = CreateMachine ("TestNativePartitionModificationOther");

        // Same foreign keys for all the machines, and only between the partitions of a same machine
        foreach (var id in new int[] { machine.Id, other.Id }) {
          Assert.That (ScalarLong ($@"
SELECT count (*) FROM public.partitionforeignkey f
  JOIN pg_catalog.pg_constraint c ON c.conname = f.constraintname
 WHERE c.conrelid = to_regclass ('pgfkpart.' || f.tablename || '_p{id}')
   AND c.confrelid = to_regclass ('pgfkpart.' || f.referencedtable || '_p{id}')"),
            Is.EqualTo (ScalarLong ("SELECT count (*) FROM public.partitionforeignkey")).And.GreaterThan (0));
        }

        var modificationId = InsertLinkOperation (machine.Id);
        var subModificationId = InsertLinkOperation (machine.Id);
        var otherModificationId = InsertLinkOperation (other.Id);
        Execute ($"UPDATE machinemodification SET parentmachinemodificationid = {modificationId} WHERE modificationid = {subModificationId}");

        // A modification of another machine can't be the parent
        Execute ("SAVEPOINT parentmachine");
        Assert.Catch (() => Execute ($"UPDATE machinemodification SET parentmachinemodificationid = {modificationId} WHERE modificationid = {otherModificationId}"));
        Execute ("ROLLBACK TO SAVEPOINT parentmachine");

        // The details and the status are deleted with the modification, the sub-modification is kept
        Execute ($"DELETE FROM machinemodification WHERE modificationid = {modificationId} AND machinemodificationmachineid = {machine.Id}");
        Assert.Multiple (() => {
          Assert.That (ScalarLong ($"SELECT count (*) FROM linkoperation WHERE modificationid = {modificationId}"), Is.EqualTo (0));
          Assert.That (ScalarLong ($"SELECT count (*) FROM machinemodificationstatus WHERE modificationid = {modificationId}"), Is.EqualTo (0));
          Assert.That (ScalarLong ($"SELECT count (*) FROM machinemodification WHERE modificationid = {subModificationId} AND parentmachinemodificationid IS NULL"), Is.EqualTo (1));
        });

        // The modification is deleted with its details
        Execute ($"DELETE FROM linkoperation WHERE modificationid = {subModificationId} AND machineid = {machine.Id}");
        Assert.That (ScalarLong ($"SELECT count (*) FROM machinemodification WHERE modificationid = {subModificationId}"), Is.EqualTo (0));

        InsertLinkOperation (machine.Id);
        Execute ($"DELETE FROM machine WHERE machineid = {machine.Id}");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("machinemodification", machine.Id), Is.False);
          Assert.That (IsPartition ("linkoperation", machine.Id), Is.False);
          Assert.That (ScalarLong ($"SELECT count (*) FROM machinemodification WHERE modificationid = {otherModificationId}"), Is.EqualTo (1));
        });
      });
    }

    /// <summary>
    /// A table that is not natively partitioned is refused
    /// </summary>
    [Test]
    public void TestNotPartitionedTable ()
    {
      RunInRolledBackTransaction (() => {
        var ex = Assert.Catch (() => Execute ("SELECT public.nativepartitioncreate ('public.machine', 1)"));
        Assert.That (ex.ToString (), Does.Contain ("is not natively partitioned"));
      });
    }

    /// <summary>
    /// The criteria of partitionedtable are used instead of the ones of the catalog:
    /// another key table, or a second level by date that the functions and the triggers ignore
    /// </summary>
    [Test]
    public void TestPartitionedTable ()
    {
      RunInRolledBackTransaction (() => {
        Assert.That (ScalarString ("SELECT keytable FROM public.nativepartitiontables WHERE tablename = 'testpartitionslot'"), Is.EqualTo ("machine"));

        Execute (@"
INSERT INTO public.partitionedtable (tablename, keytable, keycolumn, datecolumn, dateduration)
VALUES ('testpartitionslot', 'monitoredmachine', 'machineid', NULL, NULL),
       ('testpartitioncycle', 'machine', 'machineid', 'cycledatetime', '7 days')");
        Assert.Multiple (() => {
          Assert.That (ScalarString ("SELECT keytable FROM public.nativepartitiontables WHERE tablename = 'testpartitionslot'"), Is.EqualTo ("monitoredmachine"));
          Assert.That (ScalarLong ("SELECT count (*) FROM public.nativepartitiontables WHERE tablename = 'testpartitioncycle'"), Is.EqualTo (0));
        });

        var machine = CreateMachine ("TestNativePartitionCriteria");
        Assert.Multiple (() => {
          Assert.That (IsPartition ("testpartitionslot", machine.Id), Is.True);
          Assert.That (ScalarString ($"SELECT to_regclass ('pgfkpart.testpartitioncycle_p{machine.Id}')::text"), Is.Null);
        });
      });
    }

    /// <summary>
    /// The view partitionstatus returns the partitioning and the partition keys
    /// </summary>
    [Test]
    public void TestPartitionStatus ()
    {
      RunInRolledBackTransaction (() => {
        Execute ("CREATE TABLE public.testpartitionplain (id serial PRIMARY KEY, machineid integer REFERENCES public.machine)");
        Execute (@"
INSERT INTO public.partitionedtable (tablename, keytable, keycolumn, datecolumn, dateduration)
VALUES ('testpartitioncycle', 'machine', 'machineid', 'cycledatetime', '7 days')");

        Assert.Multiple (() => {
          Assert.That (GetStatus ("testpartitionslot"), Is.EqualTo ("native {machineid} machine catalog"));
          Assert.That (GetStatus ("testpartitioncycle"), Is.EqualTo ("native {machineid,cycledatetime} machine partitionedtable"));
          Assert.That (GetStatus ("testpartitionplain"), Is.EqualTo ("unpartitioned {machineid} machine catalog"));
          Assert.That (GetStatus ("reasonslot"), Is.EqualTo ("native {machineid} machine catalog"));
          Assert.That (GetStatus ("operationcycle"), Is.EqualTo ("native {machineid} monitoredmachine catalog"));
        });
      });
    }

    static string GetStatus (string table) =>
      ScalarString ($"SELECT concat_ws (' ', partitioning, partitionkeys, keytable, criteria) FROM public.partitionstatus WHERE tablename = '{table}'");

    static void RunInRolledBackTransaction (Action action)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          Execute (@"
CREATE TABLE public.testpartitionslot (
  slotid serial,
  machineid integer NOT NULL REFERENCES public.machine ON DELETE CASCADE,
  PRIMARY KEY (slotid, machineid)
) PARTITION BY LIST (machineid);
CREATE TABLE public.testpartitioncycle (
  cycleid serial,
  machineid integer NOT NULL REFERENCES public.machine ON DELETE CASCADE,
  slotid integer,
  parentid integer,
  PRIMARY KEY (cycleid, machineid),
  FOREIGN KEY (slotid, machineid) REFERENCES public.testpartitionslot ON DELETE SET NULL (slotid),
  FOREIGN KEY (parentid, machineid) REFERENCES public.testpartitioncycle ON DELETE SET NULL (parentid)
) PARTITION BY LIST (machineid)");
          action ();
        }
        finally {
          transaction.Rollback ();
        }
      }
    }

    static IMonitoredMachine CreateMachine (string name)
    {
      var daoFactory = ModelDAOHelper.DAOFactory;
      var machine = ModelDAOHelper.ModelFactory.CreateMonitoredMachine ();
      machine.Name = name;
      machine.MonitoringType = daoFactory.MachineMonitoringTypeDAO.FindById (2); // Monitored
      daoFactory.MonitoredMachineDAO.MakePersistent (machine);
      daoFactory.FlushData ();
      return machine;
    }

    static long InsertLinkOperation (int machineId)
    {
      var id = ScalarLong ("SELECT nextval ('modification_modificationid_seq')");
      Execute ($"INSERT INTO machinemodification (modificationid, modificationreferencedtable, machinemodificationmachineid) VALUES ({id}, 'LinkOperation', {machineId})");
      Execute ($"INSERT INTO linkoperation (modificationid, machineid, linkoperationbegindatetime, linkoperationdirection) VALUES ({id}, {machineId}, '2091-05-07', 1)");
      Execute ($"INSERT INTO machinemodificationstatus (modificationid, machinemodificationstatusmachineid) VALUES ({id}, {machineId})");
      return id;
    }

    static bool IsPartition (string table, long machineId) =>
      1 == ScalarLong ($@"
SELECT count (*) FROM public.nativepartitions
 WHERE tablename = '{table}' AND keyid = {machineId} AND partitionname = '{table}_p{machineId}'");

    static void Execute (string sql)
    {
      using (var command = NHibernateHelper.GetCurrentSession ().Connection.CreateCommand ()) {
        command.CommandText = sql;
        command.ExecuteNonQuery ();
      }
    }

    static long ScalarLong (string sql)
    {
      using (var command = NHibernateHelper.GetCurrentSession ().Connection.CreateCommand ()) {
        command.CommandText = sql;
        return Convert.ToInt64 (command.ExecuteScalar (), CultureInfo.InvariantCulture);
      }
    }

    static string ScalarString (string sql)
    {
      using (var command = NHibernateHelper.GetCurrentSession ().Connection.CreateCommand ()) {
        command.CommandText = sql;
        var result = command.ExecuteScalar ();
        return (result is null || result is DBNull) ? null : Convert.ToString (result, CultureInfo.InvariantCulture);
      }
    }
  }
}
