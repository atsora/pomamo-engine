// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 1938: add the analysis statuses Duplicate and DuplicatePending
  /// </summary>
  [Migration (1938)]
  public class AddAnalysisStatusDuplicate : MigrationExt
  {
    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      Database.Insert (TableName.ANALYSIS_STATUS,
                       new string[] { TableName.ANALYSIS_STATUS + "id", TableName.ANALYSIS_STATUS + "name",
                       TableName.ANALYSIS_STATUS + "category" },
                       new string[] { "22", "Duplicate", "Completed" });
      Database.Insert (TableName.ANALYSIS_STATUS,
                       new string[] { TableName.ANALYSIS_STATUS + "id", TableName.ANALYSIS_STATUS + "name",
                       TableName.ANALYSIS_STATUS + "category" },
                       new string[] { "23", "DuplicatePending", "Pending" });
    }

    /// <summary>
    /// Downgrade the database
    /// </summary>
    override public void Down ()
    {
      Database.ExecuteNonQuery (@"DELETE FROM analysisstatus WHERE analysisstatusid IN (22, 23);");
    }
  }
}
