// Copyright (C) 2027 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2013: native partitioning of the tables by machine module
  ///
  /// Not to lose the history:
  /// <item>the deletion of a sequence, an ISO file, a field or a machine mode that is used by a sequence slot, an ISO file slot,
  /// a CNC value or a machine module activity is now refused (ON DELETE RESTRICT instead of CASCADE)</item>
  /// <item>the machine module activities that reference a machine mode that was deleted (not enforced by pg_fkpart) are kept,
  /// with the value Unknown instead</item>
  ///
  /// A natively partitioned table can't inherit from another table: eventmachinemodulegeneric does not inherit from eventmachinemodule
  /// any more, and it is added to the view eventall
  ///
  /// The foreign key from toollife to toolposition includes the machine module
  /// </summary>
  [Migration (2013)]
  public class MachineModuleNativePartitioning : MigrationExt
  {
    static readonly int UNKNOWN_MACHINE_MODE_ID = 53; // MachineModeId.Unknown

    static readonly string TOOL_LIFE_FOREIGN_KEY = "fk_toollife_toolposition";

    // Table, id column
    static readonly (string Table, string Id)[] TABLES = new[] {
      (TableName.ACQUISITION_STATE, "acquisitionstateid"),
      (TableName.AUTO_SEQUENCE, "autosequenceid"),
      (TableName.CNC_ALARM, "cncalarmid"),
      (TableName.CNC_VALUE, "cncvalueid"),
      (TableName.CNC_VARIABLE, "cncvariableid"),
      (TableName.CURRENT_CNC_ALARM, "currentcncalarmid"),
      (TableName.CURRENT_CNC_VALUE, "currentcncvalueid"),
      (TableName.EVENT_MACHINE_MODULE_GENERIC, ColumnName.EVENT_ID),
      (TableName.EVENT_TOOL_LIFE, ColumnName.EVENT_ID),
      (TableName.ISO_FILE_SLOT, "isofileslotid"),
      (TableName.MACHINE_MODULE_ACTIVITY, "machinemoduleactivityid"),
      (TableName.MACHINE_MODULE_ANALYSIS_STATUS, ColumnName.MACHINE_MODULE_ID),
      (TableName.MACHINE_MODULE_DETECTION, "machinemoduledetectionid"),
      (TableName.SEQUENCE_MILESTONE, ColumnName.MACHINE_MODULE_ID),
      (TableName.SEQUENCE_SLOT, "sequenceslotid"),
      (TableName.TOOL_POSITION, ColumnName.TOOL_POSITION_ID),
      (TableName.TOOL_LIFE, "toollifeid")
    };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);

      converter.DropForeignKey (TableName.TOOL_LIFE, TOOL_LIFE_FOREIGN_KEY);
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.EVENT_MACHINE_MODULE_GENERIC} NO INHERIT public.{TableName.EVENT_MACHINE_MODULE}");
      SetEventAllView (true);

      converter.ReplaceOrphanReferences (TableName.MACHINE_MODULE_ACTIVITY, ColumnName.MACHINE_MODE_ID,
        TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, UNKNOWN_MACHINE_MODE_ID);
      // The conversion would reset the reference, but an auto-sequence requires a sequence or an operation
      DeleteOrphans (TableName.AUTO_SEQUENCE, TableName.SEQUENCE, ColumnName.SEQUENCE_ID);
      DeleteOrphans (TableName.AUTO_SEQUENCE, TableName.OPERATION, ColumnName.OPERATION_ID);
      DeleteOrphans (TableName.TOOL_LIFE, TableName.TOOL_POSITION, ColumnName.TOOL_POSITION_ID, ColumnName.MACHINE_MODULE_ID);

      // NOT VALID: they are validated once, by the conversion
      SetHistoryForeignKeys ("RESTRICT", " NOT VALID");

      foreach (var (table, id) in TABLES) {
        converter.PartitionTable (table, ColumnName.MACHINE_MODULE_ID, id);
      }
      converter.AddForeignKey (TableName.TOOL_LIFE, TOOL_LIFE_FOREIGN_KEY, ColumnName.TOOL_POSITION_ID, ColumnName.MACHINE_MODULE_ID,
        TableName.TOOL_POSITION, ColumnName.TOOL_POSITION_ID, ColumnName.MACHINE_MODULE_ID, false);
    }

    /// <summary>
    /// Downgrade the database: tables without any partition, also if they were partitioned by pg_fkpart
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      converter.DropForeignKey (TableName.TOOL_LIFE, TOOL_LIFE_FOREIGN_KEY);
      foreach (var (table, id) in TABLES) {
        converter.UnpartitionTable (table, ColumnName.MACHINE_MODULE_ID, id);
      }
      SetHistoryForeignKeys ("CASCADE", "");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.TOOL_LIFE} ADD CONSTRAINT {TOOL_LIFE_FOREIGN_KEY}
          FOREIGN KEY ({ColumnName.TOOL_POSITION_ID}) REFERENCES public.{TableName.TOOL_POSITION} ({ColumnName.TOOL_POSITION_ID}) ON UPDATE CASCADE ON DELETE CASCADE
        """);

      SetEventAllView (false);
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.EVENT_MACHINE_MODULE_GENERIC} INHERIT public.{TableName.EVENT_MACHINE_MODULE}");
    }

    /// <summary>
    /// Same columns as before, so that the privileges and the views that use eventall are kept
    /// </summary>
    /// <param name="machineModuleGeneric">Add eventmachinemodulegeneric, that is not read from the table event any more</param>
    void SetEventAllView (bool machineModuleGeneric)
    {
      var generic = machineModuleGeneric
        ? $"""
          UNION ALL
          SELECT eventid AS eventallid, eventid, eventlevelid, eventdatetime, eventtype, eventdata, '{TableName.EVENT_MACHINE_MODULE_GENERIC}' AS eventtable
            FROM public.{TableName.EVENT_MACHINE_MODULE_GENERIC}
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
        {generic}
        """);
    }

    /// <summary>
    /// Delete the rows that reference a missing row, as ON DELETE CASCADE would have done it
    /// </summary>
    void DeleteOrphans (string table, string referencedTable, string column, string keyColumn = null)
    {
      var keyCondition = keyColumn is null ? "" : $" AND f.{keyColumn} = t.{keyColumn}";
      Database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          v_count bigint;
        BEGIN
          DELETE FROM public.{table} t
           WHERE t.{column} IS NOT NULL
             AND NOT EXISTS (SELECT 1 FROM public.{referencedTable} f WHERE f.{column} = t.{column}{keyCondition});
          GET DIAGNOSTICS v_count = ROW_COUNT;
          IF v_count > 0 THEN
            RAISE WARNING 'np_convert: % rows of {table} reference a missing row of {referencedTable} with {column}: rows deleted', v_count;
          END IF;
        END
        $$
        """);
    }

    void SetHistoryForeignKeys (string onDelete, string option)
    {
      SetForeignKey (TableName.SEQUENCE_SLOT, TableName.SEQUENCE, ColumnName.SEQUENCE_ID, onDelete, option);
      SetForeignKey (TableName.ISO_FILE_SLOT, TableName.ISO_FILE, ColumnName.ISO_FILE_ID, onDelete, option);
      SetForeignKey (TableName.CNC_VALUE, TableName.FIELD, ColumnName.FIELD_ID, onDelete, option);
      SetForeignKey (TableName.MACHINE_MODULE_ACTIVITY, TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, onDelete, option);
    }

    void SetForeignKey (string table, string referencedTable, string column, string onDelete, string option)
    {
      var constraint = $"fk_{table}_{referencedTable}";
      Database.ExecuteNonQuery ($"ALTER TABLE public.{table} DROP CONSTRAINT IF EXISTS {constraint}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{table} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}) REFERENCES public.{referencedTable} ({column}) ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }
  }
}
