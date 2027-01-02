// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2008: native partitioning of operationslot, operationcycle, betweencycles and operationcycledeliverablepiece
  ///
  /// These tables reference each other: they are converted together.
  /// Run sql-scripts/CheckNativePartitioning.sql before the upgrade. The migration fails, without any change, if
  /// some rows are not in a partition or if a row references a row of another machine.
  /// The references to a missing operation, component, work order... (not enforced by pg_fkpart) are reset with a warning
  ///
  /// The deletion of an operation that is used by an operation slot is now refused (ON DELETE RESTRICT instead of CASCADE),
  /// not to lose the history. There is no foreign key on manuforderid: a manufacturing order may come from an external table
  /// </summary>
  [Migration (2008)]
  public class OperationSlotCycleNativePartitioning : MigrationExt
  {
    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);
      DropForeignKeys (converter);
      // NOT VALID: it is validated once, by the conversion
      SetOperationForeignKey ("RESTRICT", " NOT VALID");
      converter.PartitionTable (TableName.OPERATION_SLOT, ColumnName.MACHINE_ID, ColumnName.OPERATION_SLOT_ID);
      converter.PartitionTable (TableName.OPERATION_CYCLE, ColumnName.MACHINE_ID, ColumnName.OPERATION_CYCLE_ID);
      converter.PartitionTable (TableName.BETWEEN_CYCLES, ColumnName.MACHINE_ID, TableName.BETWEEN_CYCLES + "id");
      converter.PartitionTable (TableName.OPERATION_CYCLE_DELIVERABLE_PIECE, ColumnName.MACHINE_ID, TableName.OPERATION_CYCLE_DELIVERABLE_PIECE + "id");

      converter.AddForeignKey (TableName.OPERATION_CYCLE, "fk_operationcycle_operationslot", ColumnName.OPERATION_SLOT_ID, ColumnName.MACHINE_ID,
        TableName.OPERATION_SLOT, ColumnName.OPERATION_SLOT_ID, ColumnName.MACHINE_ID, true);
      AddCycleForeignKey (converter, TableName.BETWEEN_CYCLES, "fk_betweencycles_previouscycle", "previouscycleid");
      AddCycleForeignKey (converter, TableName.BETWEEN_CYCLES, "fk_betweencycles_nextcycle", "nextcycleid");
      AddCycleForeignKey (converter, TableName.OPERATION_CYCLE_DELIVERABLE_PIECE, "fk_operationcycledeliverablepiece_operationcycle", ColumnName.OPERATION_CYCLE_ID);
    }

    /// <summary>
    /// Downgrade the database: tables without any partition, also if they were partitioned by pg_fkpart
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      DropForeignKeys (converter);
      converter.UnpartitionTable (TableName.OPERATION_CYCLE_DELIVERABLE_PIECE, ColumnName.MACHINE_ID, TableName.OPERATION_CYCLE_DELIVERABLE_PIECE + "id",
        "operationcycledeliverablepiece_secondarykey");
      converter.UnpartitionTable (TableName.BETWEEN_CYCLES, ColumnName.MACHINE_ID, TableName.BETWEEN_CYCLES + "id",
        "betweencycles_previouscycleid_unique", "betweencycles_nextcycleid_unique");
      converter.UnpartitionTable (TableName.OPERATION_CYCLE, ColumnName.MACHINE_ID, ColumnName.OPERATION_CYCLE_ID);
      converter.UnpartitionTable (TableName.OPERATION_SLOT, ColumnName.MACHINE_ID, ColumnName.OPERATION_SLOT_ID);
      SetOperationForeignKey ("CASCADE", "");

      Database.ExecuteNonQuery ("""
        ALTER TABLE public.operationcycle ADD CONSTRAINT fk_operationcycle_operationslot
          FOREIGN KEY (operationslotid) REFERENCES public.operationslot (operationslotid) ON UPDATE SET NULL ON DELETE SET NULL
        """);
      Database.ExecuteNonQuery ("""
        ALTER TABLE public.betweencycles ADD CONSTRAINT fk_betweencycles_previouscycle
          FOREIGN KEY (previouscycleid) REFERENCES public.operationcycle (operationcycleid) ON UPDATE CASCADE ON DELETE CASCADE
        """);
      Database.ExecuteNonQuery ("""
        ALTER TABLE public.betweencycles ADD CONSTRAINT fk_betweencycles_nextcycle
          FOREIGN KEY (nextcycleid) REFERENCES public.operationcycle (operationcycleid) ON UPDATE CASCADE ON DELETE CASCADE
        """);
      Database.ExecuteNonQuery ("""
        ALTER TABLE public.operationcycledeliverablepiece ADD CONSTRAINT fk_operationcycledeliverablepiece_operationcycle
          FOREIGN KEY (operationcycleid) REFERENCES public.operationcycle (operationcycleid) ON UPDATE CASCADE ON DELETE CASCADE
        """);
    }

    void SetOperationForeignKey (string onDelete, string option)
    {
      Database.ExecuteNonQuery ("ALTER TABLE public.operationslot DROP CONSTRAINT IF EXISTS fk_operationslot_operation");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.operationslot ADD CONSTRAINT fk_operationslot_operation
          FOREIGN KEY (operationid) REFERENCES public.operation (operationid) ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }

    static void DropForeignKeys (NativePartitionConverter converter)
    {
      converter.DropForeignKey (TableName.OPERATION_CYCLE, "fk_operationcycle_operationslot");
      converter.DropForeignKey (TableName.BETWEEN_CYCLES, "fk_betweencycles_previouscycle");
      converter.DropForeignKey (TableName.BETWEEN_CYCLES, "fk_betweencycles_nextcycle");
      converter.DropForeignKey (TableName.OPERATION_CYCLE_DELIVERABLE_PIECE, "fk_operationcycledeliverablepiece_operationcycle");
    }

    static void AddCycleForeignKey (NativePartitionConverter converter, string table, string constraint, string column) =>
      converter.AddForeignKey (table, constraint, column, ColumnName.MACHINE_ID,
        TableName.OPERATION_CYCLE, ColumnName.OPERATION_CYCLE_ID, ColumnName.MACHINE_ID, false);
  }
}
