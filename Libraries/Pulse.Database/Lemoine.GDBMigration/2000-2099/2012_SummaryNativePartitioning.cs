// Copyright (C) 2027 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2012: native partitioning of the summary tables by machine
  ///
  /// The tables cyclecountsummary, cycledurationsummary, hourlyoperationsummary and iwpbymachinesummary are managed by some plugins:
  /// they may not exist. If one of these plugins is installed later, its table is directly natively partitioned
  /// (see TransformationProviderExt.PartitionTable)
  ///
  /// Not to lose the history:
  /// <item>the deletion of a reason, a machine mode, a machine observation state, an operation or an intermediate work piece
  /// that is used by a summary is now refused (ON DELETE RESTRICT instead of CASCADE)</item>
  /// <item>the references to a row that was deleted (not enforced by pg_fkpart) are replaced by the value Unknown, or reset.
  /// The summaries that get the same key are merged. Only a summary whose intermediate work piece was deleted
  /// is deleted, because there is no such value</item>
  /// </summary>
  [Migration (2012)]
  public class SummaryNativePartitioning : MigrationExt
  {
    static readonly string HOURLY_OPERATION_SUMMARY = "hourlyoperationsummary";

    static readonly (string Table, string Column, int? DefaultId) SHIFT = (TableName.SHIFT, ColumnName.SHIFT_ID, null);
    static readonly (string Table, string Column, int? DefaultId) OPERATION = (TableName.OPERATION, ColumnName.OPERATION_ID, null);
    static readonly (string Table, string Column, int? DefaultId) COMPONENT = (TableName.COMPONENT, ColumnName.COMPONENT_ID, null);
    static readonly (string Table, string Column, int? DefaultId) WORK_ORDER = (TableName.WORK_ORDER, ColumnName.WORK_ORDER_ID, null);
    static readonly (string Table, string Column, int? DefaultId) LINE = (TableName.LINE, ColumnName.LINE_ID, null);
    // ReasonId.Unknown, MachineModeId.Unknown, MachineObservationStateId.Unknown, ProductionStateId.Unknown
    static readonly (string Table, string Column, int? DefaultId) REASON = (TableName.REASON, ColumnName.REASON_ID, 7);
    static readonly (string Table, string Column, int? DefaultId) MACHINE_MODE = (TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, 53);
    static readonly (string Table, string Column, int? DefaultId) MACHINE_OBSERVATION_STATE = (TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, 6);
    static readonly (string Table, string Column, int? DefaultId) PRODUCTION_STATE = (TableName.PRODUCTION_STATE, ColumnName.PRODUCTION_STATE_ID, 7);

    // taskid: old name of manuforderid, if the plugin was not upgraded yet
    static readonly string[] OPERATION_KEYS = new[] { ColumnName.MANUFACTURING_ORDER_ID, ColumnName.TASK_ID };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);

      Merge (converter, TableName.REASON_SUMMARY, new[] { "reasonsummaryday" },
        new[] { REASON, MACHINE_OBSERVATION_STATE, SHIFT },
        Sum ("reasonsummarytime", "reasonsummarynumber"));
      Merge (converter, TableName.MACHINE_ACTIVITY_SUMMARY, new[] { "machineactivityday" },
        new[] { MACHINE_MODE, MACHINE_OBSERVATION_STATE, SHIFT },
        Sum ("machineactivitytime"));
      Merge (converter, TableName.PRODUCTION_STATE_SUMMARY, new[] { "day" },
        new[] { PRODUCTION_STATE, MACHINE_OBSERVATION_STATE, SHIFT },
        Sum ("productionstatesummaryduration"));
      Merge (converter, TableName.PRODUCTION_RATE_SUMMARY, new[] { "day" },
        new[] { MACHINE_OBSERVATION_STATE, SHIFT },
        Sum ("productionratesummaryduration")
          // Average, weighted by the duration
          .Append (("productionratesummaryrate", "coalesce (sum (productionratesummaryrate * productionratesummaryduration) / nullif (sum (productionratesummaryduration), 0), avg (productionratesummaryrate))"))
          .ToArray ());
      Merge (converter, TableName.CYCLE_COUNT_SUMMARY, new[] { "cyclecountsummaryday" }.Concat (OPERATION_KEYS).ToArray (),
        new[] { SHIFT, OPERATION, COMPONENT, WORK_ORDER, LINE },
        Sum ("cyclecountsummaryfull", "cyclecountsummarypartial"));
      Merge (converter, TableName.CYCLE_DURATION_SUMMARY, new[] { "cycledurationsummaryday", "cycledurationsummaryoffset" }.Concat (OPERATION_KEYS).ToArray (),
        new[] { SHIFT, OPERATION, COMPONENT, WORK_ORDER, LINE },
        Sum ("cycledurationsummarynumber", "cycledurationsummarypartial"));
      Merge (converter, HOURLY_OPERATION_SUMMARY, new[] { "hourlyoperationsummaryday", "localdatehour" }.Concat (OPERATION_KEYS).ToArray (),
        new[] { SHIFT, OPERATION, COMPONENT, WORK_ORDER, LINE },
        Sum ("hourlyoperationsummarytotalcycles", "hourlyoperationsummaryadjustedcycles", "hourlyoperationsummaryadjustedquantity", "hourlyoperationsummaryduration"));
      Merge (converter, TableName.INTERMEDIATE_WORK_PIECE_BY_MACHINE_SUMMARY,
        new[] { "iwpbymachinesummaryday", ColumnName.INTERMEDIATE_WORK_PIECE_ID }.Concat (OPERATION_KEYS).ToArray (),
        new[] { SHIFT, COMPONENT, WORK_ORDER, LINE },
        Sum ("iwpbymachinesummarycounted", "iwpbymachinesummarycorrected", "iwpbymachinesummarychecked", "iwpbymachinesummaryscrapped")
          .Append (("iwpbymachinesummarytargeted", "max (iwpbymachinesummarytargeted)"))
          .ToArray ());

      // NOT VALID: they are validated once, by the conversion
      SetHistoryForeignKeys ("RESTRICT", " NOT VALID");

      foreach (var table in GetTables ()) {
        converter.PartitionTable (table, ColumnName.MACHINE_ID, table + "id");
      }
    }

    /// <summary>
    /// Downgrade the database: tables without any partition, also if they were partitioned by pg_fkpart
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      foreach (var table in GetTables ()) {
        converter.UnpartitionTable (table, ColumnName.MACHINE_ID, table + "id");
      }
      SetHistoryForeignKeys ("CASCADE", "");
    }

    string[] GetTables () => new[] {
      TableName.REASON_SUMMARY, TableName.MACHINE_ACTIVITY_SUMMARY, TableName.PRODUCTION_STATE_SUMMARY, TableName.PRODUCTION_RATE_SUMMARY,
      TableName.CYCLE_COUNT_SUMMARY, TableName.CYCLE_DURATION_SUMMARY, HOURLY_OPERATION_SUMMARY, TableName.INTERMEDIATE_WORK_PIECE_BY_MACHINE_SUMMARY
    }.Where (t => Database.TableExists (t)).ToArray ();

    static (string Column, string Expression)[] Sum (params string[] columns) =>
      columns.Select (c => (c, $"sum ({c})")).ToArray ();

    void Merge (NativePartitionConverter converter, string table, string[] otherKeys,
      (string Table, string Column, int? DefaultId)[] references, (string Column, string Expression)[] values)
    {
      if (!Database.TableExists (table)) {
        return;
      }
      var keys = new[] { ColumnName.MACHINE_ID }
        .Concat (otherKeys)
        .Where (c => Database.ColumnExists (table, c))
        .Concat (references.Select (r => r.Column))
        .ToArray ();
      converter.MergeOrphanReferences (table, table + "id", keys, references, values);
    }

    void SetHistoryForeignKeys (string onDelete, string option)
    {
      SetForeignKey (TableName.REASON_SUMMARY, TableName.REASON, ColumnName.REASON_ID, onDelete, option);
      SetForeignKey (TableName.REASON_SUMMARY, TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, onDelete, option);
      SetForeignKey (TableName.MACHINE_ACTIVITY_SUMMARY, TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, onDelete, option);
      SetForeignKey (TableName.MACHINE_ACTIVITY_SUMMARY, TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, onDelete, option);
      SetForeignKey (HOURLY_OPERATION_SUMMARY, TableName.OPERATION, ColumnName.OPERATION_ID, onDelete, option);
      SetForeignKey (TableName.INTERMEDIATE_WORK_PIECE_BY_MACHINE_SUMMARY, TableName.INTERMEDIATE_WORK_PIECE, ColumnName.INTERMEDIATE_WORK_PIECE_ID, onDelete, option);
    }

    void SetForeignKey (string table, string referencedTable, string column, string onDelete, string option)
    {
      if (!Database.TableExists (table)) {
        return;
      }
      var constraint = $"fk_{table}_{referencedTable}";
      Database.ExecuteNonQuery ($"ALTER TABLE public.{table} DROP CONSTRAINT IF EXISTS {constraint}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{table} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}) REFERENCES public.{referencedTable} ({column}) ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }
  }
}
