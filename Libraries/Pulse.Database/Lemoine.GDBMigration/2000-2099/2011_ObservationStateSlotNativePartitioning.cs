// Copyright (C) 2027 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2011: native partitioning of observationstateslot by machine
  ///
  /// Not to lose the history:
  /// <item>the deletion of a machine observation state that is used by an observation state slot is now refused
  /// (ON DELETE RESTRICT instead of CASCADE)</item>
  /// <item>the deletion of a user only resets the user of its observation state slots
  /// (ON DELETE SET NULL instead of CASCADE), as in machineobservationstateassociation</item>
  /// <item>the observation state slots that reference a machine observation state that was deleted
  /// (not enforced by pg_fkpart) are kept, with the value Unknown instead</item>
  /// </summary>
  [Migration (2011)]
  public class ObservationStateSlotNativePartitioning : MigrationExt
  {
    static readonly int UNKNOWN_MACHINE_OBSERVATION_STATE_ID = 6; // MachineObservationStateId.Unknown

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      var converter = new NativePartitionConverter (Database);
      SetUnknownIfNoTemplate ();
      converter.ReplaceOrphanReferences (TableName.OBSERVATION_STATE_SLOT, ColumnName.MACHINE_OBSERVATION_STATE_ID,
        TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, UNKNOWN_MACHINE_OBSERVATION_STATE_ID);
      // NOT VALID: they are validated once, by the conversion
      SetForeignKey (TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, "RESTRICT", " NOT VALID");
      SetForeignKey (TableName.USER, ColumnName.USER_ID, "SET NULL", " NOT VALID");
      converter.PartitionTable (TableName.OBSERVATION_STATE_SLOT, ColumnName.MACHINE_ID, "observationstateslotid");
    }

    /// <summary>
    /// Downgrade the database: table without any partition, also if it was partitioned by pg_fkpart
    /// </summary>
    override public void Down ()
    {
      var converter = new NativePartitionConverter (Database);
      converter.UnpartitionTable (TableName.OBSERVATION_STATE_SLOT, ColumnName.MACHINE_ID, "observationstateslotid");
      SetForeignKey (TableName.MACHINE_OBSERVATION_STATE, ColumnName.MACHINE_OBSERVATION_STATE_ID, "CASCADE", "");
      SetForeignKey (TableName.USER, ColumnName.USER_ID, "CASCADE", "");
    }

    /// <summary>
    /// The conversion resets the reference to a machine state template that was deleted.
    /// Without any machine observation state either, the slot would not be valid (observationstateslotstateconstraint)
    /// </summary>
    void SetUnknownIfNoTemplate ()
    {
      Database.ExecuteNonQuery ($"""
        UPDATE public.{TableName.OBSERVATION_STATE_SLOT} s
           SET {ColumnName.MACHINE_OBSERVATION_STATE_ID} = {UNKNOWN_MACHINE_OBSERVATION_STATE_ID}
         WHERE s.{ColumnName.MACHINE_OBSERVATION_STATE_ID} IS NULL
           AND NOT EXISTS (SELECT 1 FROM public.{TableName.MACHINE_STATE_TEMPLATE} t
                            WHERE t.{ColumnName.MACHINE_STATE_TEMPLATE_ID} = s.{ColumnName.MACHINE_STATE_TEMPLATE_ID})
        """);
    }

    void SetForeignKey (string table, string column, string onDelete, string option)
    {
      var constraint = $"fk_{TableName.OBSERVATION_STATE_SLOT}_{table}";
      Database.ExecuteNonQuery ($"ALTER TABLE public.{TableName.OBSERVATION_STATE_SLOT} DROP CONSTRAINT IF EXISTS {constraint}");
      Database.ExecuteNonQuery ($"""
        ALTER TABLE public.{TableName.OBSERVATION_STATE_SLOT} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}) REFERENCES public.{table} ({column}) ON UPDATE CASCADE ON DELETE {onDelete}{option}
        """);
    }
  }
}
