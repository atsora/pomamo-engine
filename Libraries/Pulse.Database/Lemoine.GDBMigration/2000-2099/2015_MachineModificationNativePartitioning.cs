// Copyright (C) 2027 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2015: native partitioning of the machine modifications: machinemodification, its status, its logs,
  /// the 20 tables with the details of each kind of modification, and the reason proposals and the scrap reasons that come from them
  ///
  /// The foreign keys between these tables are created between the partitions of a same machine (see partitionforeignkey in the migration 2007):
  /// with about twenty tables that reference machinemodification, a foreign key between the parent tables would block the modifications
  /// of all the machines during the creation of a machine, and would make the purge of the modifications depend on the number of machines
  ///
  /// <item>The foreign key from globalmodification to machinemodification is removed, because globalmodification has no machine. The column is kept.
  /// A machine modification does not create any global modification</item>
  /// <item>The rules that delete the modification with its details use the machine, so that only its partition is read</item>
  /// <item>productioninformationshift: the foreign key to intermediateworkpiece was on the column shiftid</item>
  /// <item>A reason that is used by a reason proposal can't be deleted any more (ON DELETE RESTRICT instead of CASCADE), as for the reason slots</item>
  ///
  /// The details of a modification that reference a row that was deleted (not enforced by pg_fkpart) in a column that is not nullable are
  /// deleted with their modification, as the foreign key would have done
  /// </summary>
  [Migration (2015)]
  public class MachineModificationNativePartitioning : MigrationExt
  {
    static readonly int UNKNOWN_REASON_ID = 7; // ReasonId.Unknown

    static readonly string STATUS_MACHINE_ID = "machinemodificationstatusmachineid";
    static readonly string MODIFICATION_MACHINE_ID = "machinemodificationmachineid";
    static readonly string PARENT_ID = "parentmachinemodificationid";
    static readonly string PARENT_FOREIGN_KEY = "fk_machinemodification_machinemodification";
    static readonly string GLOBAL_FOREIGN_KEY = "fk_globalmodification_machinemodification";
    static readonly string SCRAP_REPORT_UPDATE = "scrapreportupdate";
    static readonly string SCRAP_REPORT_UPDATE_FOREIGN_KEY = "fk_scrapreport_scrapreport";
    static readonly string SCRAP_REASON_FOREIGN_KEY = "fk_scrapreasonreport_scrapreport";
    static readonly string REASON_PROPOSAL_FOREIGN_KEY = "fk_reasonproposal_reason";
    static readonly string REASON_PROPOSAL_MODIFICATION_FOREIGN_KEY = "fk_reasonproposal_reasonmachineassociation";
    static readonly string INTERMEDIATE_WORK_PIECE_FOREIGN_KEY = "fk_productioninformationshift_intermediateworkpiece";

    /// <summary>
    /// Tables with the details of a modification, one row by modification
    /// </summary>
    static readonly string[] DETAIL_TABLES = new[] {
      TableName.ACTIVITY_MANUAL,
      TableName.COMPONENT_MACHINE_ASSOCIATION,
      TableName.LINK_OPERATION,
      TableName.MACHINE_CELL_UPDATE,
      TableName.MACHINE_COMPANY_UPDATE,
      TableName.MACHINE_DEPARTMENT_UPDATE,
      TableName.MACHINE_OBSERVATION_STATE_ASSOCIATION,
      TableName.MACHINE_STATE_TEMPLATE_ASSOCIATION,
      TableName.MANUFACTURING_ORDER_MACHINE_ASSOCIATION,
      TableName.NON_CONFORMANCE_REPORT,
      TableName.OPERATION_MACHINE_ASSOCIATION,
      "processmachinestatetemplate",
      TableName.PRODUCTION_INFORMATION_SHIFT,
      TableName.REASON_MACHINE_ASSOCIATION,
      TableName.SCRAP_REPORT,
      TableName.SERIAL_NUMBER_MACHINE_STAMP,
      TableName.SERIAL_NUMBER_MODIFICATION,
      TableName.SHIFT_MACHINE_ASSOCIATION,
      TableName.WORKORDER_MACHINE_ASSOCIATION,
      TableName.WORK_ORDER_MACHINE_STAMP
    };

    /// <summary>
    /// Tables with a foreign key to machine and another one to monitoredmachine: the partitions are the ones of machine, as for machinemodification.
    /// Else the partition would be dropped with the monitored machine only, and the modifications would remain without their details
    /// </summary>
    static readonly string[] MACHINE_KEY_TABLES = new[] {
      TableName.LINK_OPERATION,
      TableName.REASON_MACHINE_ASSOCIATION
    };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);

      SetIntermediateWorkPieceForeignKey ();
      converter.ReplaceOrphanReferences (TableName.REASON_MACHINE_ASSOCIATION, ColumnName.REASON_ID,
        TableName.REASON, ColumnName.REASON_ID, UNKNOWN_REASON_ID);
      converter.ReplaceOrphanReferences (TableName.REASON_PROPOSAL, ColumnName.REASON_ID,
        TableName.REASON, ColumnName.REASON_ID, UNKNOWN_REASON_ID);
      foreach (var table in DETAIL_TABLES) {
        DeleteModificationsWithOrphanDetails (table);
      }
      // A table can't be altered while some checks of a deferred constraint are pending
      Database.ExecuteNonQuery ("SET CONSTRAINTS ALL IMMEDIATE");
      Database.ExecuteNonQuery ("SET CONSTRAINTS ALL DEFERRED");
      // NOT VALID: it is validated once, by the conversion
      SetReasonProposalForeignKey ("RESTRICT", " NOT VALID");

      foreach (var table in DETAIL_TABLES) {
        DropDeleteRule (table);
        converter.DropForeignKey (table, GetForeignKey (table));
      }
      converter.DropForeignKey (TableName.MACHINE_MODIFICATION_STATUS, GetForeignKey (TableName.MACHINE_MODIFICATION_STATUS));
      converter.DropForeignKey (TableName.MACHINE_MODIFICATION_LOG, GetForeignKey (TableName.MACHINE_MODIFICATION_LOG));
      converter.DropForeignKey (TableName.GLOBAL_MODIFICATION, GLOBAL_FOREIGN_KEY);
      converter.DropForeignKey (TableName.MACHINE_MODIFICATION, PARENT_FOREIGN_KEY);
      converter.DropForeignKey (TableName.SCRAP_REPORT, SCRAP_REPORT_UPDATE_FOREIGN_KEY);
      converter.DropForeignKey (TableName.SCRAP_REASON_REPORT, SCRAP_REASON_FOREIGN_KEY);
      converter.DropForeignKey (TableName.REASON_PROPOSAL, REASON_PROPOSAL_MODIFICATION_FOREIGN_KEY);

      foreach (var table in MACHINE_KEY_TABLES) {
        Database.ExecuteNonQuery ($"""
          INSERT INTO public.partitionedtable (tablename, keytable, keycolumn) VALUES ('{table}', '{TableName.MACHINE}', '{ColumnName.MACHINE_ID}')
          """);
      }

      converter.PartitionTable (TableName.MACHINE_MODIFICATION, MODIFICATION_MACHINE_ID, ColumnName.MODIFICATION_ID);
      converter.PartitionTable (TableName.MACHINE_MODIFICATION_STATUS, STATUS_MACHINE_ID, ColumnName.MODIFICATION_ID);
      converter.PartitionTable (TableName.MACHINE_MODIFICATION_LOG, ColumnName.MACHINE_ID, "logid");
      foreach (var table in DETAIL_TABLES) {
        converter.PartitionTable (table, ColumnName.MACHINE_ID, ColumnName.MODIFICATION_ID);
      }
      converter.PartitionTable (TableName.REASON_PROPOSAL, ColumnName.MACHINE_ID, "reasonproposalid");
      converter.PartitionTable (TableName.SCRAP_REASON_REPORT, ColumnName.MACHINE_ID, "scrapreasonreportid");

      converter.AddPartitionForeignKey (TableName.MACHINE_MODIFICATION, PARENT_FOREIGN_KEY, PARENT_ID,
        TableName.MACHINE_MODIFICATION, ColumnName.MODIFICATION_ID, "SET NULL");
      AddModificationForeignKey (converter, TableName.MACHINE_MODIFICATION_STATUS);
      AddModificationForeignKey (converter, TableName.MACHINE_MODIFICATION_LOG);
      foreach (var table in DETAIL_TABLES) {
        AddModificationForeignKey (converter, table);
        AddDeleteRule (table, $" AND {MODIFICATION_MACHINE_ID} = old.{ColumnName.MACHINE_ID}");
      }
      converter.AddPartitionForeignKey (TableName.SCRAP_REPORT, SCRAP_REPORT_UPDATE_FOREIGN_KEY, SCRAP_REPORT_UPDATE,
        TableName.SCRAP_REPORT, ColumnName.MODIFICATION_ID, "RESTRICT");
      converter.AddPartitionForeignKey (TableName.SCRAP_REASON_REPORT, SCRAP_REASON_FOREIGN_KEY, ColumnName.MODIFICATION_ID,
        TableName.SCRAP_REPORT, ColumnName.MODIFICATION_ID, "CASCADE");
      converter.AddPartitionForeignKey (TableName.REASON_PROPOSAL, REASON_PROPOSAL_MODIFICATION_FOREIGN_KEY, ColumnName.MODIFICATION_ID,
        TableName.REASON_MACHINE_ASSOCIATION, ColumnName.MODIFICATION_ID, "CASCADE");
    }

    /// <summary>
    /// Downgrade the database: tables without any partition, also if they were partitioned by pg_fkpart
    ///
    /// The foreign key of productioninformationshift remains corrected
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);

      foreach (var table in DETAIL_TABLES) {
        DropDeleteRule (table);
        converter.DropPartitionForeignKey (table, GetForeignKey (table));
      }
      converter.DropPartitionForeignKey (TableName.MACHINE_MODIFICATION_STATUS, GetForeignKey (TableName.MACHINE_MODIFICATION_STATUS));
      converter.DropPartitionForeignKey (TableName.MACHINE_MODIFICATION_LOG, GetForeignKey (TableName.MACHINE_MODIFICATION_LOG));
      converter.DropPartitionForeignKey (TableName.MACHINE_MODIFICATION, PARENT_FOREIGN_KEY);
      converter.DropPartitionForeignKey (TableName.SCRAP_REPORT, SCRAP_REPORT_UPDATE_FOREIGN_KEY);
      converter.DropPartitionForeignKey (TableName.SCRAP_REASON_REPORT, SCRAP_REASON_FOREIGN_KEY);
      converter.DropPartitionForeignKey (TableName.REASON_PROPOSAL, REASON_PROPOSAL_MODIFICATION_FOREIGN_KEY);

      converter.UnpartitionTable (TableName.SCRAP_REASON_REPORT, ColumnName.MACHINE_ID, "scrapreasonreportid");
      converter.UnpartitionTable (TableName.REASON_PROPOSAL, ColumnName.MACHINE_ID, "reasonproposalid");
      foreach (var table in DETAIL_TABLES) {
        converter.UnpartitionTable (table, ColumnName.MACHINE_ID, ColumnName.MODIFICATION_ID);
      }
      converter.UnpartitionTable (TableName.MACHINE_MODIFICATION_LOG, ColumnName.MACHINE_ID, "logid");
      converter.UnpartitionTable (TableName.MACHINE_MODIFICATION_STATUS, STATUS_MACHINE_ID, ColumnName.MODIFICATION_ID);
      converter.UnpartitionTable (TableName.MACHINE_MODIFICATION, MODIFICATION_MACHINE_ID, ColumnName.MODIFICATION_ID);

      foreach (var table in MACHINE_KEY_TABLES) {
        Database.ExecuteNonQuery ($"DELETE FROM public.partitionedtable WHERE tableschema = 'public' AND tablename = '{table}'");
      }

      SetReasonProposalForeignKey ("CASCADE", "");
      AddPlainForeignKey (TableName.MACHINE_MODIFICATION, PARENT_FOREIGN_KEY, PARENT_ID, TableName.MACHINE_MODIFICATION, "SET NULL");
      AddPlainForeignKey (TableName.GLOBAL_MODIFICATION, GLOBAL_FOREIGN_KEY, PARENT_ID, TableName.MACHINE_MODIFICATION, "SET NULL");
      AddPlainForeignKey (TableName.MACHINE_MODIFICATION_STATUS, GetForeignKey (TableName.MACHINE_MODIFICATION_STATUS), ColumnName.MODIFICATION_ID,
        TableName.MACHINE_MODIFICATION, "CASCADE");
      AddPlainForeignKey (TableName.MACHINE_MODIFICATION_LOG, GetForeignKey (TableName.MACHINE_MODIFICATION_LOG), ColumnName.MODIFICATION_ID,
        TableName.MACHINE_MODIFICATION, "CASCADE");
      foreach (var table in DETAIL_TABLES) {
        AddPlainForeignKey (table, GetForeignKey (table), ColumnName.MODIFICATION_ID, TableName.MACHINE_MODIFICATION, "CASCADE");
        AddDeleteRule (table, "");
      }
      AddPlainForeignKey (TableName.SCRAP_REPORT, SCRAP_REPORT_UPDATE_FOREIGN_KEY, SCRAP_REPORT_UPDATE, TableName.SCRAP_REPORT, "RESTRICT");
      AddPlainForeignKey (TableName.SCRAP_REASON_REPORT, SCRAP_REASON_FOREIGN_KEY, ColumnName.MODIFICATION_ID, TableName.SCRAP_REPORT, "CASCADE");
      AddPlainForeignKey (TableName.REASON_PROPOSAL, REASON_PROPOSAL_MODIFICATION_FOREIGN_KEY, ColumnName.MODIFICATION_ID,
        TableName.REASON_MACHINE_ASSOCIATION, "CASCADE");
    }

    static string GetForeignKey (string table) => $"fk_{table}_{TableName.MACHINE_MODIFICATION}";

    void AddModificationForeignKey (NativePartitionConverter converter, string table) =>
      converter.AddPartitionForeignKey (table, GetForeignKey (table), ColumnName.MODIFICATION_ID,
        TableName.MACHINE_MODIFICATION, ColumnName.MODIFICATION_ID, "CASCADE");

    void AddPlainForeignKey (string table, string constraint, string column, string referencedTable, string action)
    {
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{table} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}) REFERENCES public.{referencedTable} ({ColumnName.MODIFICATION_ID}) ON UPDATE {action} ON DELETE {action}
        """);
    }

    void DropDeleteRule (string table)
    {
      Database.ExecuteNonQuery ($"DROP RULE IF EXISTS {table}_delete ON public.{table}");
    }

    void AddDeleteRule (string table, string machineCondition)
    {
      Database.ExecuteNonQuery ($"""
        CREATE RULE {table}_delete AS ON DELETE TO public.{table}
          DO ALSO DELETE FROM public.{TableName.MACHINE_MODIFICATION} WHERE {ColumnName.MODIFICATION_ID} = old.{ColumnName.MODIFICATION_ID}{machineCondition}
        """);
    }

    /// <summary>
    /// The foreign key was on shiftid instead of intermediateworkpieceid. NOT VALID: it is validated by the conversion
    /// </summary>
    void SetIntermediateWorkPieceForeignKey ()
    {
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.PRODUCTION_INFORMATION_SHIFT} DROP CONSTRAINT IF EXISTS {INTERMEDIATE_WORK_PIECE_FOREIGN_KEY}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.PRODUCTION_INFORMATION_SHIFT} ADD CONSTRAINT {INTERMEDIATE_WORK_PIECE_FOREIGN_KEY}
          FOREIGN KEY ({ColumnName.INTERMEDIATE_WORK_PIECE_ID})
          REFERENCES public.{TableName.INTERMEDIATE_WORK_PIECE} ({ColumnName.INTERMEDIATE_WORK_PIECE_ID})
          ON UPDATE CASCADE ON DELETE CASCADE NOT VALID
        """);
    }

    void SetReasonProposalForeignKey (string onDelete, string option)
    {
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.REASON_PROPOSAL} DROP CONSTRAINT IF EXISTS {REASON_PROPOSAL_FOREIGN_KEY}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.REASON_PROPOSAL} ADD CONSTRAINT {REASON_PROPOSAL_FOREIGN_KEY}
          FOREIGN KEY ({ColumnName.REASON_ID}) REFERENCES public.{TableName.REASON} ({ColumnName.REASON_ID})
          ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }

    /// <summary>
    /// Delete the modifications whose details reference a missing row in a column that is not nullable.
    /// Else the conversion would delete the details only
    /// </summary>
    /// <param name="table">table of the details</param>
    void DeleteModificationsWithOrphanDetails (string table)
    {
      Database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          r record;
          v_count bigint;
        BEGIN
          FOR r IN SELECT a.attname AS columnname, f.confrelid::regclass AS foreigntable, fa.attname AS foreigncolumn
                     FROM pg_catalog.pg_constraint f
                     JOIN pg_catalog.pg_attribute a ON a.attrelid = f.conrelid AND a.attnum = f.conkey[1]
                     JOIN pg_catalog.pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = f.confkey[1]
                    WHERE f.conrelid = 'public.{table}'::regclass AND f.contype = 'f' AND cardinality (f.conkey) = 1 AND a.attnotnull
                      AND a.attname NOT IN ('{ColumnName.MODIFICATION_ID}', '{ColumnName.MACHINE_ID}')
                    ORDER BY f.conname LOOP
            CREATE TEMP TABLE np_modification ON COMMIT DROP AS SELECT 0::bigint AS id LIMIT 0;
            EXECUTE format ('INSERT INTO pg_temp.np_modification
                             SELECT d.{ColumnName.MODIFICATION_ID} FROM public.{table} d WHERE NOT EXISTS (SELECT 1 FROM %s f WHERE f.%I = d.%I)',
                            r.foreigntable, r.foreigncolumn, r.columnname);
            GET DIAGNOSTICS v_count = ROW_COUNT;
            IF v_count > 0 THEN
              RAISE WARNING 'np_convert: % modifications of {table} reference a missing row of % with %: deleted', v_count, r.foreigntable, r.columnname;
              DELETE FROM public.{table} WHERE {ColumnName.MODIFICATION_ID} IN (SELECT id FROM pg_temp.np_modification);
              DELETE FROM public.{TableName.MACHINE_MODIFICATION} WHERE {ColumnName.MODIFICATION_ID} IN (SELECT id FROM pg_temp.np_modification);
            END IF;
            DROP TABLE pg_temp.np_modification;
          END LOOP;
        END
        $$
        """);
    }
  }
}
