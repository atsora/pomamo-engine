// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Data;
using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2009: native partitioning of shiftsummary, shiftsummarysection and shiftsummarycontent by machine
  ///
  /// <item>A column machineid, copied from shiftsummary, is added to shiftsummarysection and shiftsummarycontent</item>
  /// <item>The foreign key of the table optask_taskinstance (plugin OpTasks), if it is installed, is replaced by a foreign key
  /// that includes the machine. A reference to the summary of another machine is reset</item>
  /// </summary>
  [Migration (2009)]
  public class ShiftSummaryNativePartitioning : MigrationExt
  {
    static readonly string SHIFT_SUMMARY_ID = TableName.SHIFT_SUMMARY + "id";
    static readonly string[] CHILD_TABLES = new[] { TableName.SHIFT_SUMMARY_SECTION, TableName.SHIFT_SUMMARY_CONTENT };

    static readonly string TASK_INSTANCE = "optask_taskinstance";
    static readonly string TASK_INSTANCE_SHIFT_SUMMARY_ID = "taskinstanceshiftsummaryid";
    static readonly string TASK_INSTANCE_MACHINE_ID = "taskinstancemachineid";
    static readonly string TASK_INSTANCE_FOREIGN_KEY = "fk_optask_taskinstance_shiftsummary";

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);
      DropForeignKeys (converter);
      foreach (var table in CHILD_TABLES) {
        AddMachineColumn (table);
      }

      converter.PartitionTable (TableName.SHIFT_SUMMARY, ColumnName.MACHINE_ID, SHIFT_SUMMARY_ID);
      foreach (var table in CHILD_TABLES) {
        converter.PartitionTable (table, ColumnName.MACHINE_ID, table + "id");
        converter.AddForeignKey (table, GetForeignKey (table), SHIFT_SUMMARY_ID, ColumnName.MACHINE_ID,
          TableName.SHIFT_SUMMARY, SHIFT_SUMMARY_ID, ColumnName.MACHINE_ID, false);
      }

      if (IsTaskInstance ()) {
        Database.ExecuteNonQuery ($"""
          UPDATE public.{TASK_INSTANCE} t SET {TASK_INSTANCE_SHIFT_SUMMARY_ID} = NULL
          WHERE t.{TASK_INSTANCE_SHIFT_SUMMARY_ID} IS NOT NULL
            AND NOT EXISTS (SELECT 1 FROM public.{TableName.SHIFT_SUMMARY} s
                            WHERE s.{SHIFT_SUMMARY_ID} = t.{TASK_INSTANCE_SHIFT_SUMMARY_ID} AND s.{ColumnName.MACHINE_ID} = t.{TASK_INSTANCE_MACHINE_ID})
          """);
        converter.AddForeignKey (TASK_INSTANCE, TASK_INSTANCE_FOREIGN_KEY, TASK_INSTANCE_SHIFT_SUMMARY_ID, TASK_INSTANCE_MACHINE_ID,
          TableName.SHIFT_SUMMARY, SHIFT_SUMMARY_ID, ColumnName.MACHINE_ID, true);
      }
    }

    /// <summary>
    /// Downgrade the database
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      DropForeignKeys (converter);
      converter.UnpartitionTable (TableName.SHIFT_SUMMARY_SECTION, ColumnName.MACHINE_ID, TableName.SHIFT_SUMMARY_SECTION + "id",
        "shiftsummarysection_shiftsummaryid_shiftsummarysectionke_unique");
      converter.UnpartitionTable (TableName.SHIFT_SUMMARY_CONTENT, ColumnName.MACHINE_ID, TableName.SHIFT_SUMMARY_CONTENT + "id",
        "shiftsummarycontent_shiftsummaryid_shiftsummarycontentge_unique");
      converter.UnpartitionTable (TableName.SHIFT_SUMMARY, ColumnName.MACHINE_ID, SHIFT_SUMMARY_ID);

      foreach (var table in CHILD_TABLES) {
        Database.RemoveColumn (table, ColumnName.MACHINE_ID);
        Database.GenerateForeignKey (table, SHIFT_SUMMARY_ID,
                                     TableName.SHIFT_SUMMARY, SHIFT_SUMMARY_ID,
                                     Migrator.Framework.ForeignKeyConstraint.Cascade);
      }
      if (IsTaskInstance ()) {
        Database.ExecuteNonQuery ($"""
          ALTER TABLE public.{TASK_INSTANCE} ADD CONSTRAINT {TASK_INSTANCE_FOREIGN_KEY}
            FOREIGN KEY ({TASK_INSTANCE_SHIFT_SUMMARY_ID}) REFERENCES public.{TableName.SHIFT_SUMMARY} ({SHIFT_SUMMARY_ID}) ON DELETE SET NULL
          """);
      }
    }

    void AddMachineColumn (string table)
    {
      Database.AddColumn (table, new Column (ColumnName.MACHINE_ID, DbType.Int32, ColumnProperty.Null));
      Database.ExecuteNonQuery ($"""
        UPDATE public.{table} t SET {ColumnName.MACHINE_ID} = s.{ColumnName.MACHINE_ID}
        FROM public.{TableName.SHIFT_SUMMARY} s
        WHERE s.{SHIFT_SUMMARY_ID} = t.{SHIFT_SUMMARY_ID}
        """);
      // The unique constraint is deferred, and a table can't be altered while some checks are pending
      Database.ExecuteNonQuery ("SET CONSTRAINTS ALL IMMEDIATE");
      Database.ExecuteNonQuery ("SET CONSTRAINTS ALL DEFERRED");
      Database.ExecuteNonQuery ($"ALTER TABLE public.{table} ALTER COLUMN {ColumnName.MACHINE_ID} SET NOT NULL");
      Database.GenerateForeignKey (table, ColumnName.MACHINE_ID,
                                   TableName.MACHINE, ColumnName.MACHINE_ID,
                                   Migrator.Framework.ForeignKeyConstraint.Cascade);
    }

    void DropForeignKeys (NativePartitionConverter converter)
    {
      foreach (var table in CHILD_TABLES) {
        converter.DropForeignKey (table, GetForeignKey (table));
      }
      if (IsTaskInstance ()) {
        converter.DropForeignKey (TASK_INSTANCE, TASK_INSTANCE_FOREIGN_KEY);
      }
    }

    static string GetForeignKey (string table) => $"fk_{table}_{TableName.SHIFT_SUMMARY}";

    /// <summary>
    /// Is the table of the plugin OpTasks there, in its version 2 or later ?
    /// </summary>
    bool IsTaskInstance () =>
      Database.TableExists (TASK_INSTANCE) && Database.ColumnExists (TASK_INSTANCE, TASK_INSTANCE_SHIFT_SUMMARY_ID);
  }
}
