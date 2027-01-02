// Copyright (C) 2027 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2014: native partitioning of the facts, of the states by machine, of the work order slots, of the events by machine
  /// and of the tables by line
  ///
  /// Some of these tables have only one row by machine (machinestatus, monitoredmachineanalysisstatus, operationslotsplit,
  /// productionanalysisstatus). They are partitioned on purpose: they are updated very often, and without any partition
  /// the rows of several machines are in the same pages, which causes many serialization failures between the machines
  ///
  /// Not to lose the history:
  /// <item>the deletion of a machine mode that is used by a fact is now refused (ON DELETE RESTRICT instead of CASCADE)</item>
  /// <item>the facts and the current states of the machines that reference a row that was deleted (not enforced by pg_fkpart) are kept,
  /// with the value Unknown instead</item>
  ///
  /// A key of autoreasonstate is unique by machine: it was already the case with pg_fkpart, but not without it
  ///
  /// A natively partitioned table can't inherit from another table: eventmachinegeneric does not inherit from eventmachine any more,
  /// and it is added to the view eventall (see also the migration 2013 for eventmachinemodulegeneric)
  ///
  /// The foreign key from workorderlinequantity to workorderline includes the line
  /// </summary>
  [Migration (2014)]
  public class MachineAndLineNativePartitioning : MigrationExt
  {
    static readonly int UNKNOWN_REASON_ID = 7; // ReasonId.Unknown
    static readonly int UNKNOWN_MACHINE_MODE_ID = 53; // MachineModeId.Unknown
    static readonly int UNKNOWN_MACHINE_OBSERVATION_STATE_ID = 6; // MachineObservationStateId.Unknown

    static readonly string CNC_MACHINE_MODE_ID = "cncmachinemodeid";
    static readonly string WORK_ORDER_LINE_ID = "workorderlineid";
    static readonly string WORK_ORDER_LINE_FOREIGN_KEY = "fk_workorderlinequantity_workorderline";
    static readonly string WORK_ORDER_LINE_QUANTITY_UNIQUE = "workorderlinequantity_unique";

    // Table, partition key, id column
    static readonly (string Table, string Key, string Id)[] TABLES = new[] {
      (TableName.AUTO_REASON_STATE, ColumnName.MACHINE_ID, "autoreasonstateid"),
      (TableName.CURRENT_MACHINE_MODE, ColumnName.MACHINE_ID, "currentmachinemodeid"),
      (TableName.EVENT_MACHINE_GENERIC, ColumnName.MACHINE_ID, ColumnName.EVENT_ID),
      (TableName.FACT, ColumnName.MACHINE_ID, "factid"),
      (TableName.MACHINE_STATUS, ColumnName.MACHINE_ID, ColumnName.MACHINE_ID),
      (TableName.MONITORED_MACHINE_ANALYSIS_STATUS, ColumnName.MACHINE_ID, ColumnName.MACHINE_ID),
      (TableName.OPERATION_SLOT_SPLIT, ColumnName.MACHINE_ID, ColumnName.MACHINE_ID),
      (TableName.PRODUCTION_ANALYSIS_STATUS, ColumnName.MACHINE_ID, ColumnName.MACHINE_ID),
      (TableName.WORK_ORDER_SLOT, ColumnName.MACHINE_ID, "workorderslotid"),
      (TableName.WORK_ORDER_LINE, ColumnName.LINE_ID, WORK_ORDER_LINE_ID),
      (TableName.WORK_ORDER_LINE_QUANTITY, ColumnName.LINE_ID, "workorderlinequantityid")
    };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);

      converter.DropForeignKey (TableName.WORK_ORDER_LINE_QUANTITY, WORK_ORDER_LINE_FOREIGN_KEY);
      FixWorkOrderLineQuantityLine ();

      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.EVENT_MACHINE_GENERIC} NO INHERIT public.{TableName.EVENT_MACHINE}");
      SetEventAllView (true);

      ReplaceOrphanMachineModes (converter, TableName.FACT, ColumnName.MACHINE_MODE_ID);
      ReplaceOrphanMachineModes (converter, TableName.CURRENT_MACHINE_MODE, ColumnName.MACHINE_MODE_ID);
      ReplaceOrphanMachineModes (converter, TableName.MACHINE_STATUS, ColumnName.MACHINE_MODE_ID);
      ReplaceOrphanMachineModes (converter, TableName.MACHINE_STATUS, CNC_MACHINE_MODE_ID);
      converter.ReplaceOrphanReferences (TableName.MACHINE_STATUS, ColumnName.REASON_ID,
        TableName.REASON, ColumnName.REASON_ID, UNKNOWN_REASON_ID);
      converter.ReplaceOrphanReferences (TableName.MACHINE_STATUS, ColumnName.MACHINE_OBSERVATION_STATE_ID,
        TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, UNKNOWN_MACHINE_OBSERVATION_STATE_ID);

      // NOT VALID: it is validated once, by the conversion
      SetFactForeignKey ("RESTRICT", " NOT VALID");

      foreach (var (table, key, id) in TABLES) {
        converter.PartitionTable (table, key, id);
      }
      converter.AddForeignKey (TableName.WORK_ORDER_LINE_QUANTITY, WORK_ORDER_LINE_FOREIGN_KEY, WORK_ORDER_LINE_ID, ColumnName.LINE_ID,
        TableName.WORK_ORDER_LINE, WORK_ORDER_LINE_ID, ColumnName.LINE_ID, false);
    }

    /// <summary>
    /// Downgrade the database: tables without any partition, also if they were partitioned by pg_fkpart
    ///
    /// The machine is kept in the unique constraint of autoreasonstate, because several machines may have the same key
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      converter.DropForeignKey (TableName.WORK_ORDER_LINE_QUANTITY, WORK_ORDER_LINE_FOREIGN_KEY);
      foreach (var (table, key, id) in TABLES) {
        converter.UnpartitionTable (table, key, id, WORK_ORDER_LINE_QUANTITY_UNIQUE);
      }
      SetFactForeignKey ("CASCADE", "");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.WORK_ORDER_LINE_QUANTITY} ADD CONSTRAINT {WORK_ORDER_LINE_FOREIGN_KEY}
          FOREIGN KEY ({WORK_ORDER_LINE_ID}) REFERENCES public.{TableName.WORK_ORDER_LINE} ({WORK_ORDER_LINE_ID}) ON UPDATE CASCADE ON DELETE CASCADE
        """);

      SetEventAllView (false);
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.EVENT_MACHINE_GENERIC} INHERIT public.{TableName.EVENT_MACHINE}");
    }

    /// <summary>
    /// Without pg_fkpart, nothing checked that a quantity has the same line as its work order line
    /// </summary>
    void FixWorkOrderLineQuantityLine ()
    {
      Database.ExecuteNonQuery ($"""
        UPDATE public.{TableName.WORK_ORDER_LINE_QUANTITY} q SET {ColumnName.LINE_ID} = l.{ColumnName.LINE_ID}
          FROM public.{TableName.WORK_ORDER_LINE} l
         WHERE l.{WORK_ORDER_LINE_ID} = q.{WORK_ORDER_LINE_ID} AND l.{ColumnName.LINE_ID} <> q.{ColumnName.LINE_ID}
        """);
    }

    void ReplaceOrphanMachineModes (NativePartitionConverter converter, string table, string column) =>
      converter.ReplaceOrphanReferences (table, column, TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, UNKNOWN_MACHINE_MODE_ID);

    /// <summary>
    /// Same columns as before, so that the privileges and the views that use eventall are kept
    /// </summary>
    /// <param name="machineGeneric">Add eventmachinegeneric, that is not read from the table event any more</param>
    void SetEventAllView (bool machineGeneric)
    {
      var generic = machineGeneric
        ? $"""
          UNION ALL
          SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, eventtype, eventdata, '{TableName.EVENT_MACHINE_GENERIC}' AS eventtable
            FROM public.{TableName.EVENT_MACHINE_GENERIC}
          """
        : "";
      Database.ExecuteNonQuery ($"""
        CREATE OR REPLACE VIEW public.eventall AS
        SELECT event.eventid AS eventallid, event.*,
          CASE WHEN substring(event.tableoid::regclass::citext from '^.........') = 'pgfkpart.'
          THEN substring(event.tableoid::regclass::citext from '(pgfkpart.)#"_*#"([_]p[0-9]+)' for '#')::citext
          ELSE event.tableoid::regclass::citext
          END AS eventtable
        FROM public.event
        UNION ALL
        SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, 'EventLongPeriod' AS eventtype, '[]' AS eventdata, 'eventlongperiod' AS eventtable FROM public.eventlongperiod
        UNION ALL
        SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, 'EventCncValue' AS eventtype, '[]' AS eventdata, 'eventcncvalue' AS eventtable FROM public.eventcncvalue
        UNION ALL
        SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, 'EventToolLife' AS eventtype, '[]' AS eventdata, 'eventtoollife' AS eventtable FROM public.eventtoollife
        UNION ALL
        SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, eventtype, eventdata, '{TableName.EVENT_MACHINE_MODULE_GENERIC}' AS eventtable
          FROM public.{TableName.EVENT_MACHINE_MODULE_GENERIC}
        {generic}
        """);
    }

    void SetFactForeignKey (string onDelete, string option)
    {
      var constraint = $"fk_{TableName.FACT}_{TableName.MACHINE_MODE}";
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.FACT} DROP CONSTRAINT IF EXISTS {constraint}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.FACT} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({ColumnName.MACHINE_MODE_ID}) REFERENCES public.{TableName.MACHINE_MODE} ({ColumnName.MACHINE_MODE_ID})
          ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }
  }
}
