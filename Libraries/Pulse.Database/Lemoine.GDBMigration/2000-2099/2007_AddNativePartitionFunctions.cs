// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Core.Log;
using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Migration 2007: functions to manage the native (declarative) PostgreSQL partitions by machine,
  /// that replace the extension pg_fkpart. No table is converted by this migration
  ///
  /// A natively partitioned table is a table that is partitioned by LIST on a single column, with a foreign key
  /// from this column to machine, monitoredmachine, machinemodule or linetable (the key table).
  /// It is read from the PostgreSQL catalog, so there is nothing to keep synchronized, except for the tables of partitionedtable:
  /// their criteria are used instead. It is required for a second level of partitions by date.
  /// The partitions are pgfkpart.{table}_p{id}, as with pg_fkpart
  ///
  /// <item>partitionedtable: table of the partitioning criteria that can't be deduced from the catalog</item>
  /// <item>partitionforeignkey: table of the foreign keys between two partitioned tables that are created partition by partition</item>
  /// <item>partitionstatus: view of the partitioning (native, pgfkpart, unpartitioned) and of the partition keys of the tables</item>
  /// <item>nativepartitiontables: view of the natively partitioned tables, with a single level</item>
  /// <item>nativepartitions: view of their partitions</item>
  /// <item>nativepartitioncreate: create if needed the partition of a table</item>
  /// <item>nativepartitionforeignkeys: create the missing foreign keys of partitionforeignkey of a partition</item>
  /// <item>nativepartitioncreatekey: create the partitions of all the tables for a new row of a key table</item>
  /// <item>nativepartitiondropkey: drop the partitions of all the tables for a row of a key table</item>
  /// <item>nativepartitioncomplete: create all the missing partitions</item>
  /// <item>nativepartitiondroporphans: drop the partitions whose row in the key table does not exist any more</item>
  /// <item>triggers _partition_insert and _partition_delete on the key tables</item>
  ///
  /// The tables with a second level by date (cncdata) are excluded from the functions and the triggers: they have their own functions
  /// </summary>
  [Migration (2007)]
  public class AddNativePartitionFunctions : MigrationExt
  {
    static readonly ILog log = LogManager.GetLogger (typeof (AddNativePartitionFunctions).FullName);

    static readonly string LOCK_TIMEOUT = "10s";

    // Key tables and their id column
    static readonly (string Table, string Column)[] KEY_TABLES = {
      (TableName.MACHINE, ColumnName.MACHINE_ID),
      (TableName.MONITORED_MACHINE, ColumnName.MACHINE_ID),
      (TableName.MACHINE_MODULE, ColumnName.MACHINE_MODULE_ID),
      (TableName.LINE, "lineid")
    };

    /// <summary>
    /// Update the database
    /// </summary>
    override public void Up ()
    {
      AddPartitionedTable ();
      AddPartitionForeignKeyTable ();
      AddViews ();
      AddForeignKeyFunction ();
      AddCreateFunctions ();
      AddDropFunctions ();
      AddTriggers ();
    }

    /// <summary>
    /// Downgrade the database
    /// </summary>
    override public void Down ()
    {
      foreach (var (table, _) in KEY_TABLES) {
        Database.ExecuteNonQuery ($"DROP TRIGGER IF EXISTS _partition_insert ON public.{table}");
        Database.ExecuteNonQuery ($"DROP TRIGGER IF EXISTS _partition_delete ON public.{table}");
      }
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitionkeyinsert ()");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitionkeydelete ()");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitiondroporphans ()");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitioncomplete ()");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitiondropkey (text, integer)");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitioncreatekey (text, integer)");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitioncreate (regclass, integer)");
      Database.ExecuteNonQuery ("DROP FUNCTION IF EXISTS public.nativepartitionforeignkeys (regclass, integer)");
      Database.ExecuteNonQuery ("DROP VIEW IF EXISTS public.partitionstatus");
      Database.ExecuteNonQuery ("DROP VIEW IF EXISTS public.nativepartitions");
      Database.ExecuteNonQuery ("DROP VIEW IF EXISTS public.nativepartitiontables");
      Database.ExecuteNonQuery ("DROP TABLE IF EXISTS public.partitionforeignkey");
      Database.ExecuteNonQuery ("DROP TABLE IF EXISTS public.partitionedtable");
    }

    void AddPartitionForeignKeyTable ()
    {
      // A foreign key between two partitioned tables has one constraint by partition in the catalog, and each partition is also
      // referenced by the parent table. Two consequences when many tables reference the same one:
      // - the creation of a partition locks the existing partitions, which blocks the insertions of the other machines
      // - the first deletion in a partition prepares the requests of the referencing tables on all their partitions
      // With a foreign key between the two partitions of a same machine, a machine has no effect on the other ones
      Database.ExecuteNonQuery ("""
        CREATE TABLE public.partitionforeignkey (
          tableschema text NOT NULL DEFAULT 'public',
          tablename text NOT NULL,
          constraintname text NOT NULL,
          columnname text NOT NULL,
          referencedtable text NOT NULL,
          referencedcolumn text NOT NULL,
          ondelete text NOT NULL,
          CONSTRAINT partitionforeignkey_pkey PRIMARY KEY (tableschema, tablename, constraintname),
          CONSTRAINT partitionforeignkey_ondelete CHECK (ondelete IN ('CASCADE', 'RESTRICT', 'SET NULL'))
        )
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON TABLE public.partitionforeignkey IS
        'Foreign keys between two natively partitioned tables of the same schema that are created between the partitions of a same machine (or machine module, line), and not between the parent tables, so that the creation of a machine does not lock the partitions of the other ones. The partition key is added to the columns. Used by nativepartitionforeignkeys'
        """);
    }

    void AddForeignKeyFunction ()
    {
      // Called for each new partition: the foreign key is created with the second one of its two partitions.
      // There is no ON UPDATE action, as for the other foreign keys with the partition key: the ids are never updated
      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitionforeignkeys (p_table regclass, p_keyid integer)
        RETURNS integer
        LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_count integer := 0;
        BEGIN
          IF NOT EXISTS (SELECT 1 FROM public.partitionforeignkey d JOIN pg_catalog.pg_class c ON c.oid = p_table AND c.relname IN (d.tablename, d.referencedtable)) THEN
            RETURN 0;
          END IF;
          -- The partitions are found by their name: the view nativepartitions would be too slow here, it is run for each new partition
          FOR r IN
            WITH f AS MATERIALIZED (
              SELECT d.constraintname, d.columnname, d.referencedcolumn, d.ondelete,
                     to_regclass (format ('%I.%I', d.tableschema, d.tablename)) AS tableid,
                     to_regclass (format ('%I.%I', d.tableschema, d.referencedtable)) AS referencedtableid,
                     to_regclass (format ('pgfkpart.%I', d.tablename || '_p' || p_keyid)) AS partition,
                     to_regclass (format ('pgfkpart.%I', d.referencedtable || '_p' || p_keyid)) AS referencedpartition
                FROM public.partitionforeignkey d
                JOIN pg_catalog.pg_class c ON c.oid = p_table AND c.relname IN (d.tablename, d.referencedtable)
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace AND n.nspname = d.tableschema)
            SELECT f.*, a.attname AS keycolumn, ra.attname AS referencedkeycolumn
              FROM f
              JOIN pg_catalog.pg_inherits i ON i.inhrelid = f.partition AND i.inhparent = f.tableid
              JOIN pg_catalog.pg_inherits ri ON ri.inhrelid = f.referencedpartition AND ri.inhparent = f.referencedtableid
              JOIN pg_catalog.pg_partitioned_table p ON p.partrelid = f.tableid
              JOIN pg_catalog.pg_attribute a ON a.attrelid = f.tableid AND a.attnum = p.partattrs[0]
              JOIN pg_catalog.pg_partitioned_table rp ON rp.partrelid = f.referencedtableid
              JOIN pg_catalog.pg_attribute ra ON ra.attrelid = f.referencedtableid AND ra.attnum = rp.partattrs[0]
             WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_constraint c WHERE c.conrelid = f.partition AND c.conname = f.constraintname)
             ORDER BY f.tableid::text, f.constraintname
          LOOP
            EXECUTE format ('ALTER TABLE %s ADD CONSTRAINT %I FOREIGN KEY (%I, %I) REFERENCES %s (%I, %I) ON DELETE %s%s',
                            r.partition, r.constraintname, r.columnname, r.keycolumn, r.referencedpartition, r.referencedcolumn, r.referencedkeycolumn,
                            r.ondelete, CASE r.ondelete WHEN 'SET NULL' THEN format (' (%I)', r.columnname) ELSE '' END);
            v_count := v_count + 1;
          END LOOP;
          RETURN v_count;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitionforeignkeys (regclass, integer) IS
        'Create the missing foreign keys of partitionforeignkey from and to the partition of a table. Return the number of created foreign keys.'
        """);
    }

    void AddPartitionedTable ()
    {
      Database.ExecuteNonQuery ($"""
        CREATE TABLE public.partitionedtable (
          tableschema text NOT NULL DEFAULT 'public',
          tablename text NOT NULL,
          keytable text NOT NULL,
          keycolumn text NOT NULL,
          datecolumn text,
          dateduration interval,
          CONSTRAINT partitionedtable_pkey PRIMARY KEY (tableschema, tablename),
          CONSTRAINT partitionedtable_keytable CHECK (keytable IN ({string.Join (", ", Array.ConvertAll (KEY_TABLES, k => $"'{k.Table}'"))})),
          CONSTRAINT partitionedtable_date CHECK ((datecolumn IS NULL) = (dateduration IS NULL)),
          CONSTRAINT partitionedtable_dateduration CHECK (dateduration > interval '0')
        )
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON TABLE public.partitionedtable IS
        'Partitioning criteria that can''t be deduced from the PostgreSQL catalog, mainly the second level by date. A table that is not here is managed from the catalog. To update when one of these tables is renamed or dropped'
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON COLUMN public.partitionedtable.datecolumn IS
        'Column of the second level of partitions, by date (NULL: only one level). The functions nativepartition* do not manage the tables with two levels'
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON COLUMN public.partitionedtable.dateduration IS
        'Duration of a partition of the second level'
        """);
      // The cncdata tables may be created later: a row without any table has no effect
      Database.ExecuteNonQuery ("""
        INSERT INTO public.partitionedtable (tablename, keytable, keycolumn, datecolumn, dateduration)
        VALUES ('cncdatasample', 'machinemodule', 'machinemoduleid', 'cncdatasamplebegindatetime', '7 days'),
               ('cncdatasamplearchive', 'machinemodule', 'machinemoduleid', 'cncdatasamplearchivebegindatetime', '3 months'),
               ('cncdataperiod', 'machinemodule', 'machinemoduleid', 'cncdataperiodbegindatetime', '7 days'),
               ('cncdataperiodarchive', 'machinemodule', 'machinemoduleid', 'cncdataperiodarchivebegindatetime', '3 months')
        """);
    }

    void AddViews ()
    {
      var keyTableNames = string.Join (", ", Array.ConvertAll (KEY_TABLES, k => $"'{k.Table}'"));
      var keyTableValues = string.Join (", ", Array.ConvertAll (KEY_TABLES, k => $"('{k.Table}', '{k.Column}')"));

      // A table of partitionedtable uses its key table, the other ones the foreign key of their partition key
      Database.ExecuteNonQuery ($"""
        CREATE OR REPLACE VIEW public.nativepartitiontables AS
        SELECT c.oid::regclass AS tableid,
               n.nspname::text AS tableschema,
               c.relname::text AS tablename,
               a.attname::text AS keycolumn,
               k.keytable,
               k.keytablecolumn
          FROM pg_catalog.pg_partitioned_table p
          JOIN pg_catalog.pg_class c ON c.oid = p.partrelid AND NOT c.relispartition
          JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
          JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = p.partattrs[0]
          LEFT JOIN public.partitionedtable d ON d.tableschema = n.nspname AND d.tablename = c.relname
          LEFT JOIN LATERAL (
            SELECT kc.relname::text AS keytable
              FROM pg_catalog.pg_constraint f
              JOIN pg_catalog.pg_class kc ON kc.oid = f.confrelid AND kc.relnamespace = 'public'::regnamespace
             WHERE f.conrelid = c.oid AND f.contype = 'f' AND f.conkey = ARRAY[a.attnum]
               AND kc.relname IN ({keyTableNames})
             ORDER BY kc.relname DESC LIMIT 1) f ON true
          JOIN (VALUES {keyTableValues}) k (keytable, keytablecolumn) ON k.keytable = coalesce (d.keytable, f.keytable)
         WHERE p.partstrat = 'l' AND p.partnatts = 1
           AND d.datecolumn IS NULL
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON VIEW public.nativepartitiontables IS
        'Tables natively partitioned only by machine, monitored machine, machine module or line (keytable): from partitionedtable if the table is there, else from the PostgreSQL catalog'
        """);

      // A value of a bigint column is quoted in the partition bound
      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE VIEW public.nativepartitions AS
        SELECT t.tableid, t.tableschema, t.tablename, t.keycolumn, t.keytable,
               c.oid::regclass AS partitionid,
               c.relname::text AS partitionname,
               substring (pg_get_expr (c.relpartbound, c.oid) FROM 'IN \(''?(\d+)''?\)')::integer AS keyid
          FROM public.nativepartitiontables t
          JOIN pg_catalog.pg_inherits i ON i.inhparent = t.tableid
          JOIN pg_catalog.pg_class c ON c.oid = i.inhrelid
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON VIEW public.nativepartitions IS
        'Partitions of the tables of nativepartitiontables, with the id of their machine, machine module or line (keyid)'
        """);

      // The key column of a pg_fkpart partition is the one of its CHECK constraint
      Database.ExecuteNonQuery ($"""
        CREATE OR REPLACE VIEW public.partitionstatus AS
        WITH children AS (
          SELECT i.inhparent, count (*) AS partitions, min (i.inhrelid::bigint)::oid AS firstpartition
            FROM pg_catalog.pg_inherits i
            JOIN pg_catalog.pg_class pc ON pc.oid = i.inhrelid
           WHERE pc.relispartition OR pc.relnamespace = to_regnamespace ('pgfkpart')
           GROUP BY i.inhparent
        )
        SELECT n.nspname::text AS tableschema,
               c.relname::text AS tablename,
               CASE WHEN c.relkind = 'p' THEN 'native'
                    WHEN ch.partitions IS NOT NULL THEN 'pgfkpart'
                    ELSE 'unpartitioned' END AS partitioning,
               array_remove (ARRAY[coalesce (pk.attname, d.keycolumn, f.keycolumn), d.datecolumn], NULL) AS partitionkeys,
               coalesce (d.keytable, f.keytable) AS keytable,
               d.dateduration,
               CASE WHEN d.tablename IS NOT NULL THEN 'partitionedtable' ELSE 'catalog' END AS criteria,
               coalesce (ch.partitions, 0) AS partitions
          FROM pg_catalog.pg_class c
          JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
          LEFT JOIN public.partitionedtable d ON d.tableschema = n.nspname AND d.tablename = c.relname
          LEFT JOIN children ch ON ch.inhparent = c.oid
          LEFT JOIN LATERAL (
            SELECT a.attname::text AS attname
              FROM pg_catalog.pg_attribute a
             WHERE a.attrelid = c.oid
               AND a.attname = coalesce (
                     (SELECT pa.attname FROM pg_catalog.pg_partitioned_table p
                        JOIN pg_catalog.pg_attribute pa ON pa.attrelid = p.partrelid AND pa.attnum = p.partattrs[0]
                       WHERE p.partrelid = c.oid),
                     (SELECT ca.attname FROM pg_catalog.pg_constraint cc
                        JOIN pg_catalog.pg_attribute ca ON ca.attrelid = cc.conrelid AND ca.attnum = cc.conkey[1]
                       WHERE c.relkind = 'r' AND cc.conrelid = ch.firstpartition AND cc.contype = 'c' AND cc.conname LIKE '\_\_%\_check'
                       LIMIT 1))) pk ON true
          LEFT JOIN LATERAL (
            SELECT kc.relname::text AS keytable, a.attname::text AS keycolumn
              FROM pg_catalog.pg_constraint f
              JOIN pg_catalog.pg_class kc ON kc.oid = f.confrelid AND kc.relnamespace = 'public'::regnamespace
              JOIN pg_catalog.pg_attribute a ON a.attrelid = f.conrelid AND a.attnum = f.conkey[1]
             WHERE f.conrelid = c.oid AND f.contype = 'f' AND cardinality (f.conkey) = 1
               AND kc.relname IN ({keyTableNames})
               AND (pk.attname IS NULL OR a.attname = pk.attname)
             ORDER BY kc.relname DESC, a.attnum LIMIT 1) f ON true
         WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition
           AND c.relnamespace IS DISTINCT FROM to_regnamespace ('pgfkpart')
           AND n.nspname NOT LIKE 'pg\_%'
           AND NOT (n.nspname = 'public' AND c.relname IN ({keyTableNames}))
           AND coalesce (d.keytable, f.keytable) IS NOT NULL
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON VIEW public.partitionstatus IS
        'Partitioning of each table that is linked to a machine, a monitored machine, a machine module or a line: native, pgfkpart or unpartitioned, with its partition keys (two with a second level by date). criteria: where the key table and the date come from'
        """);
    }

    void AddCreateFunctions ()
    {
      // The partition is prepared on its own then attached: the parent table is not locked in ACCESS EXCLUSIVE mode.
      // The indexes, the unique and exclusion constraints and the foreign keys are not copied by LIKE:
      // ATTACH PARTITION creates them from the parent table (an exclusion constraint that is already there
      // is not recognized by ATTACH, it would be duplicated)
      Database.ExecuteNonQuery ($"""
        CREATE OR REPLACE FUNCTION public.nativepartitioncreate (p_table regclass, p_keyid integer)
        RETURNS regclass
        LANGUAGE plpgsql
        SET lock_timeout = '{LOCK_TIMEOUT}'
        AS
        $$
        DECLARE
          v_table text;
          v_name text;
          v_owner name;
          v_partition regclass;
        BEGIN
          SELECT tablename INTO v_table FROM public.nativepartitiontables WHERE tableid = p_table;
          IF NOT FOUND THEN
            RAISE EXCEPTION 'nativepartitioncreate: % is not natively partitioned by machine, or has a second level by date', p_table;
          END IF;

          -- One partition creation at a time for a table
          PERFORM pg_advisory_xact_lock (hashtext ('nativepartition.' || v_table));

          SELECT partitionid INTO v_partition FROM public.nativepartitions WHERE tableid = p_table AND keyid = p_keyid;
          IF FOUND THEN
            RETURN v_partition;
          END IF;

          v_name := v_table || '_p' || p_keyid;
          IF octet_length (v_name) > 63 THEN
            RAISE EXCEPTION 'nativepartitioncreate: the partition name % is too long', v_name;
          END IF;
          IF to_regnamespace ('pgfkpart') IS NULL THEN
            CREATE SCHEMA pgfkpart;
          END IF;
          IF to_regclass (format ('pgfkpart.%I', v_name)) IS NOT NULL THEN
            RAISE EXCEPTION 'nativepartitioncreate: pgfkpart.% already exists but is not a partition of %', v_name, p_table;
          END IF;
          EXECUTE format ('CREATE TABLE pgfkpart.%I (LIKE %s INCLUDING ALL EXCLUDING INDEXES EXCLUDING IDENTITY)', v_name, p_table);
          -- Same owner as the table, also if another super user creates the partition
          SELECT pg_get_userbyid (relowner) INTO STRICT v_owner FROM pg_catalog.pg_class WHERE oid = p_table;
          IF v_owner <> current_user THEN
            EXECUTE format ('ALTER TABLE pgfkpart.%I OWNER TO %I', v_name, v_owner);
          END IF;
          EXECUTE format ('ALTER TABLE %s ATTACH PARTITION pgfkpart.%I FOR VALUES IN (%s)', p_table, v_name, p_keyid);
          PERFORM public.nativepartitionforeignkeys (p_table, p_keyid);
          RETURN format ('pgfkpart.%I', v_name)::regclass;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitioncreate (regclass, integer) IS
        'Create if needed the partition pgfkpart.<table>_p<id> of a natively partitioned table. Return the partition.'
        """);

      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitioncreatekey (p_keytable text, p_keyid integer)
        RETURNS integer
        LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_count integer := 0;
        BEGIN
          -- Always in the same order, not to have any deadlock between two concurrent creations
          FOR r IN
            SELECT t.tableid FROM public.nativepartitiontables t
             WHERE t.keytable = p_keytable
               AND NOT EXISTS (SELECT 1 FROM public.nativepartitions p WHERE p.tableid = t.tableid AND p.keyid = p_keyid)
             ORDER BY t.tableschema, t.tablename
          LOOP
            PERFORM public.nativepartitioncreate (r.tableid, p_keyid);
            v_count := v_count + 1;
          END LOOP;
          RETURN v_count;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitioncreatekey (text, integer) IS
        'Create the missing partitions of a row of machine, monitoredmachine, machinemodule or linetable. Return the number of created partitions.'
        """);

      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitioncomplete ()
        RETURNS integer
        LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_keyid integer;
          v_count integer := 0;
        BEGIN
          FOR r IN SELECT DISTINCT keytable, keytablecolumn FROM public.nativepartitiontables ORDER BY keytable LOOP
            FOR v_keyid IN EXECUTE format ('SELECT %I FROM public.%I ORDER BY 1', r.keytablecolumn, r.keytable) LOOP
              v_count := v_count + public.nativepartitioncreatekey (r.keytable, v_keyid);
            END LOOP;
          END LOOP;
          RETURN v_count;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitioncomplete () IS
        'Create all the missing partitions of the natively partitioned tables. Return the number of created partitions.'
        """);
    }

    void AddDropFunctions ()
    {
      // PostgreSQL refuses to drop a partition that is referenced by a foreign key, even from an empty table,
      // and to detach it while some rows reference it. So the referencing tables are processed first,
      // and a referenced partition is emptied, detached, then dropped.
      // The other partitions, that are the biggest ones, are dropped at once, without any row by row delete.
      // The foreign keys between two partitions (partitionforeignkey) are dropped first: they only lock the partitions to drop.
      //
      // A machine and its monitored machine have the same id. The trigger on machine runs before the cascade
      // to monitoredmachine: the partitions of both must be dropped together (operationcycle references operationslot)
      Database.ExecuteNonQuery ($"""
        CREATE OR REPLACE FUNCTION public.nativepartitiondropkey (p_keytable text, p_keyid integer)
        RETURNS integer
        LANGUAGE plpgsql
        SET lock_timeout = '{LOCK_TIMEOUT}'
        AS
        $$
        DECLARE
          v_keytables text[] := CASE WHEN p_keytable = 'machine' THEN ARRAY['machine', 'monitoredmachine'] ELSE ARRAY[p_keytable] END;
          v_tables oid[];
          v_table oid;
          v_partition regclass;
          v_count integer := 0;
          r record;
        BEGIN
          FOR r IN
            WITH p AS (SELECT partitionid FROM public.nativepartitions WHERE keytable = ANY (v_keytables) AND keyid = p_keyid)
            SELECT f.conrelid::regclass AS partition, f.conname FROM pg_catalog.pg_constraint f
             WHERE f.contype = 'f' AND f.conparentid = 0 AND f.conrelid IN (SELECT partitionid FROM p) AND f.confrelid IN (SELECT partitionid FROM p)
             ORDER BY f.conrelid, f.conname
          LOOP
            EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT %I', r.partition, r.conname);
          END LOOP;

          SELECT array_agg (tableid::oid ORDER BY tableschema, tablename) INTO v_tables
            FROM public.nativepartitions WHERE keytable = ANY (v_keytables) AND keyid = p_keyid;

          WHILE cardinality (v_tables) > 0 LOOP
            -- Next table that is not referenced by another remaining table
            SELECT t INTO v_table FROM unnest (v_tables) WITH ORDINALITY AS u (t, o)
             WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_constraint f
                                WHERE f.contype = 'f' AND f.confrelid = t AND f.conrelid <> t AND f.conrelid = ANY (v_tables))
             ORDER BY o LIMIT 1;
            IF NOT FOUND THEN
              RAISE EXCEPTION 'nativepartitiondropkey: circular foreign keys between %', v_tables::regclass[];
            END IF;

            SELECT partitionid INTO STRICT v_partition FROM public.nativepartitions WHERE tableid = v_table AND keyid = p_keyid;
            IF EXISTS (SELECT 1 FROM pg_catalog.pg_constraint WHERE contype = 'f' AND confrelid = v_table) THEN
              EXECUTE format ('DELETE FROM %s', v_partition);
              EXECUTE format ('ALTER TABLE %s DETACH PARTITION %s', v_table::regclass, v_partition);
            END IF;
            EXECUTE format ('DROP TABLE %s', v_partition);
            v_tables := array_remove (v_tables, v_table);
            v_count := v_count + 1;
          END LOOP;
          RETURN v_count;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitiondropkey (text, integer) IS
        'Drop the partitions, with their data, of a row of machine (and monitoredmachine), monitoredmachine, machinemodule or linetable. Return the number of dropped partitions.'
        """);

      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitiondroporphans ()
        RETURNS integer
        LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_exists boolean;
          v_count integer := 0;
        BEGIN
          FOR r IN
            SELECT DISTINCT p.keytable, t.keytablecolumn, p.keyid
              FROM public.nativepartitions p
              JOIN public.nativepartitiontables t USING (tableid)
             WHERE p.keyid IS NOT NULL
             ORDER BY p.keytable, p.keyid
          LOOP
            EXECUTE format ('SELECT EXISTS (SELECT 1 FROM public.%I WHERE %I = %s)', r.keytable, r.keytablecolumn, r.keyid) INTO v_exists;
            IF NOT v_exists THEN
              v_count := v_count + public.nativepartitiondropkey (r.keytable, r.keyid);
            END IF;
          END LOOP;
          RETURN v_count;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        COMMENT ON FUNCTION public.nativepartitiondroporphans () IS
        'Drop the partitions, with their data, whose machine, monitored machine, machine module or line does not exist any more. Return the number of dropped partitions.'
        """);
    }

    void AddTriggers ()
    {
      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitionkeyinsert ()
        RETURNS trigger
        LANGUAGE plpgsql AS
        $$
        BEGIN
          PERFORM public.nativepartitioncreatekey (TG_TABLE_NAME::text, (to_jsonb (NEW) ->> TG_ARGV[0])::integer);
          RETURN NULL;
        END
        $$
        """);
      Database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION public.nativepartitionkeydelete ()
        RETURNS trigger
        LANGUAGE plpgsql AS
        $$
        BEGIN
          PERFORM public.nativepartitiondropkey (TG_TABLE_NAME::text, (to_jsonb (OLD) ->> TG_ARGV[0])::integer);
          RETURN OLD;
        END
        $$
        """);
      foreach (var (table, column) in KEY_TABLES) {
        // The triggers of a same event run in the order of their names: the leading underscore makes this one run
        // before machine_observationstateslot_inserter_trigger, that inserts a row in observationstateslot
        Database.ExecuteNonQuery ($"""
          CREATE TRIGGER _partition_insert
            AFTER INSERT ON public.{table}
            FOR EACH ROW EXECUTE FUNCTION public.nativepartitionkeyinsert ('{column}')
          """);
        Database.ExecuteNonQuery ($"""
          CREATE TRIGGER _partition_delete
            BEFORE DELETE ON public.{table}
            FOR EACH ROW EXECUTE FUNCTION public.nativepartitionkeydelete ('{column}')
          """);
      }
    }
  }
}
