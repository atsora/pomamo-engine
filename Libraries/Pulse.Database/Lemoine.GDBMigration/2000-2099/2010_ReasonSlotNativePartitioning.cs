// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2010: native partitioning of reasonslot by machine
  ///
  /// Not to lose the history:
  /// <item>the deletion of a reason, a machine mode or a machine observation state that is used by a reason slot is now refused
  /// (ON DELETE RESTRICT instead of CASCADE)</item>
  /// <item>the reason slots that reference a reason, a machine mode or a machine observation state that was deleted
  /// (not enforced by pg_fkpart) are kept, with the value Unknown instead</item>
  /// </summary>
  [Migration (2010)]
  public class ReasonSlotNativePartitioning : MigrationExt
  {
    // Table, id column, id of the value Unknown (ReasonId.Unknown, MachineModeId.Unknown, MachineObservationStateId.Unknown)
    static readonly (string Table, string Column, int UnknownId)[] REFERENCES = new[] {
      (TableName.REASON, ColumnName.REASON_ID, 7),
      (TableName.MACHINE_MODE, ColumnName.MACHINE_MODE_ID, 53),
      (TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, 6),
    };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);
      foreach (var reference in REFERENCES) {
        converter.ReplaceOrphanReferences (TableName.REASON_SLOT, reference.Column, reference.Table, reference.Column, reference.UnknownId);
      }
      foreach (var reference in REFERENCES) {
        // NOT VALID: it is validated once, by the conversion
        SetForeignKey (reference.Table, reference.Column, "RESTRICT", " NOT VALID");
      }
      converter.PartitionTable (TableName.REASON_SLOT, ColumnName.MACHINE_ID, ColumnName.REASON_SLOT_ID);
    }

    /// <summary>
    /// Downgrade the database: table without any partition, also if it was partitioned by pg_fkpart
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      converter.UnpartitionTable (TableName.REASON_SLOT, ColumnName.MACHINE_ID, ColumnName.REASON_SLOT_ID);
      foreach (var reference in REFERENCES) {
        SetForeignKey (reference.Table, reference.Column, "CASCADE", "");
      }
    }

    void SetForeignKey (string table, string column, string onDelete, string option)
    {
      var constraint = $"fk_{TableName.REASON_SLOT}_{table}";
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.REASON_SLOT} DROP CONSTRAINT IF EXISTS {constraint}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.REASON_SLOT} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}) REFERENCES public.{table} ({column}) ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }
  }
}
