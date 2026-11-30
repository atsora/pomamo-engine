// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Data;

using Lemoine.Core.Log;
using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 1937: scrapreasonreport with a serial scrapreasonreportid
  ///
  /// Migration 1905 declared nonconformancereasonid with ColumnProperty.PrimaryKey too.
  /// With two primary key columns, the Migrator makes a compound primary key and removes
  /// the Identity property, so scrapreasonreportid was not created as a serial column:
  /// the sequence scrapreasonreport_scrapreasonreportid_seq used by the mapping is missing.
  /// Migration 1905 is fixed for the new databases.
  ///
  /// No row could be inserted in scrapreasonreport without its sequence, so the table is empty
  /// in the databases with the previous migration 1905: it is re-created as in migration 1905
  /// </summary>
  [Migration (1937)]
  public class FixScrapReasonReportSequence : MigrationExt
  {
    static readonly ILog log = LogManager.GetLogger (typeof (FixScrapReasonReportSequence).FullName);

    static readonly string ID_COLUMN = TableName.SCRAP_REASON_REPORT + "id";
    static readonly string SEQUENCE = $"{TableName.SCRAP_REASON_REPORT}_{ID_COLUMN}_seq";

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      if (!Database.TableExists (TableName.SCRAP_REASON_REPORT)) {
        log.Error ($"Up: table {TableName.SCRAP_REASON_REPORT} does not exist");
        return;
      }
      var sequenceExists = Convert.ToInt64 (Database.ExecuteScalar ($"""
        SELECT COUNT(*) FROM pg_class WHERE relkind='S' AND relname='{SEQUENCE}'
        """));
      if (0 < sequenceExists) {
        // Table created by the fixed migration 1905
        return;
      }

      var nbRows = Convert.ToInt64 (Database.ExecuteScalar ($"""
        SELECT COUNT(*) FROM {TableName.SCRAP_REASON_REPORT}
        """));
      if (0 < nbRows) {
        log.Fatal ($"Up: {nbRows} rows in {TableName.SCRAP_REASON_REPORT} while its sequence {SEQUENCE} is missing");
        throw new InvalidOperationException ($"Unexpected rows in {TableName.SCRAP_REASON_REPORT}");
      }

      if (IsPartitioned (TableName.SCRAP_REASON_REPORT)) {
        UnpartitionTable (TableName.SCRAP_REASON_REPORT);
      }
      Database.RemoveTable (TableName.SCRAP_REASON_REPORT);
      CreateScrapReasonReportTable ();
      PartitionTable (TableName.SCRAP_REASON_REPORT, TableName.MACHINE);
    }

    /// <summary>
    /// Downgrade the database
    /// </summary>
    override public void Down ()
    {
      // Nothing to do: the table is the one of migration 1905
    }

    /// <summary>
    /// Same table as in migration 1905
    /// </summary>
    void CreateScrapReasonReportTable ()
    {
      Database.AddTable (TableName.SCRAP_REASON_REPORT,
                        new Column (ID_COLUMN, DbType.Int32, ColumnProperty.PrimaryKeyWithIdentity),
                        new Column (ColumnName.MODIFICATION_ID, DbType.Int64, ColumnProperty.NotNull),
                        new Column (ColumnName.MACHINE_ID, DbType.Int32, ColumnProperty.NotNull),
                        new Column (ColumnName.NON_CONFORMANCE_REASON_ID, DbType.Int32, ColumnProperty.NotNull),
                        new Column ("scrapreasonquantity", DbType.Int32, ColumnProperty.NotNull));
      Database.GenerateForeignKey (TableName.SCRAP_REASON_REPORT, ColumnName.MODIFICATION_ID,
                                  TableName.SCRAP_REPORT, ColumnName.MODIFICATION_ID,
                                  Migrator.Framework.ForeignKeyConstraint.Cascade);
      Database.GenerateForeignKey (TableName.SCRAP_REASON_REPORT, ColumnName.MACHINE_ID,
                                  TableName.MACHINE, ColumnName.MACHINE_ID,
                                  Migrator.Framework.ForeignKeyConstraint.Cascade);
      Database.GenerateForeignKey (TableName.SCRAP_REASON_REPORT, ColumnName.NON_CONFORMANCE_REASON_ID,
                                  TableName.NON_CONFORMANCE_REASON, ColumnName.NON_CONFORMANCE_REASON_ID,
                                  Migrator.Framework.ForeignKeyConstraint.Restrict);
      AddIndex (TableName.SCRAP_REASON_REPORT,
                ColumnName.MACHINE_ID,
                ColumnName.MODIFICATION_ID);
    }
  }
}
