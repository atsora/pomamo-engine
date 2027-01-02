// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Text.RegularExpressions;
using Lemoine.Core.Log;
using Migrator.Framework;

namespace Lemoine.GDBMigration
{
  /// <summary>
  /// Convert a table of the public schema to the native partitioning by machine (or monitored machine, machine module, line),
  /// from the partitioning of pg_fkpart or from a table without any partition. See also the migration 2007
  ///
  /// The final table is the same in both cases
  ///
  /// <item>The partitions of pg_fkpart are attached with their data and their indexes. Only the primary key, the exclusion constraints
  /// and the unique constraints without the partition key are built again</item>
  /// <item>The data of a table without any partition is copied</item>
  /// <item>pg_fkpart does not enforce the foreign keys to the tables that are not partitioned: they are restored.
  /// An orphan reference is reset, or its row is deleted if the column is not nullable, with a warning</item>
  /// <item>The partition key is added to the primary key and to the unique constraints, if it is not in them yet</item>
  /// <item>The views (at any level, also the ones of a customer), the functions on the row type, the rules, the triggers,
  /// the privileges and the comments are kept</item>
  /// <item>The foreign keys that reference the table are dropped: the caller adds the composite ones with AddForeignKey or AddPartitionForeignKey</item>
  ///
  /// Everything is made by temporary functions, in the transaction of the migration
  ///
  /// Note: no curly bracket in the SQL requests, the logger of the Migrator considers them as a format
  /// </summary>
  internal class NativePartitionConverter
  {
    static readonly ILog log = LogManager.GetLogger (typeof (NativePartitionConverter).FullName);

    static readonly Regex IDENTIFIER_REGEX = new Regex ("^[a-z_][a-z0-9_]*$");
    static readonly int MIN_SERVER_VERSION = 170000;

    readonly ITransformationProvider m_database;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="database">not null</param>
    public NativePartitionConverter (ITransformationProvider database)
    {
      if (database is null) {
        log.Fatal ("NativePartitionConverter: database is null");
        throw new ArgumentNullException (nameof (database));
      }
      m_database = database;

      var version = Convert.ToInt32 (m_database.ExecuteScalar ("SELECT current_setting ('server_version_num')::integer"));
      if (version < MIN_SERVER_VERSION) {
        log.Fatal ($"NativePartitionConverter: PostgreSQL version {version} is not supported");
        throw new NotSupportedException ($"The native partitioning requires PostgreSQL 17 or later, version number is {version}");
      }
      CreateDependentFunctions ();
      CreateConvertFunction ();
    }

    /// <summary>
    /// Partition a table, whether it is partitioned by pg_fkpart or not partitioned yet.
    /// Nothing is done if the table does not exist or is already natively partitioned
    /// </summary>
    /// <param name="table">Table in the public schema</param>
    /// <param name="keyColumn">Partition key, with a foreign key to machine, monitoredmachine, machinemodule or linetable</param>
    /// <param name="idColumn">Id column, that is the current primary key</param>
    public void PartitionTable (string table, string keyColumn, string idColumn) =>
      Run (table, keyColumn, idColumn, true);

    /// <summary>
    /// Change a natively partitioned table back to a table without any partition (also if it was partitioned by pg_fkpart before)
    /// </summary>
    /// <param name="table">Table in the public schema</param>
    /// <param name="keyColumn">Partition key</param>
    /// <param name="idColumn">Id column, that becomes the primary key</param>
    /// <param name="uniqueConstraints">Unique constraints the partition key was added to</param>
    public void UnpartitionTable (string table, string keyColumn, string idColumn, params string[] uniqueConstraints) =>
      Run (table, keyColumn, idColumn, false, uniqueConstraints);

    void Run (string table, string keyColumn, string idColumn, bool native, params string[] uniqueConstraints)
    {
      CheckIdentifiers (table, keyColumn, idColumn);
      CheckIdentifiers (uniqueConstraints);
      var uniques = string.Join (",", uniqueConstraints);
      m_database.ExecuteNonQuery (
        $"SELECT pg_temp.np_convert ('{table}', '{keyColumn}', '{idColumn}', {(native ? "TRUE" : "FALSE")}, string_to_array ('{uniques}', ','))");
    }

    /// <summary>
    /// Drop a foreign key between two tables to convert, if it exists. To run before the conversion of any of the two tables
    /// </summary>
    /// <param name="table"></param>
    /// <param name="constraint"></param>
    public void DropForeignKey (string table, string constraint)
    {
      CheckIdentifiers (table, constraint);
      m_database.ExecuteNonQuery ($"ALTER TABLE public.{table} DROP CONSTRAINT IF EXISTS {constraint}");
    }

    /// <summary>
    /// Add a foreign key between two natively partitioned tables, with the partition key.
    /// The id is never updated, so there is no specific ON UPDATE action
    /// (ON UPDATE SET NULL would also reset the partition key)
    /// </summary>
    /// <param name="table"></param>
    /// <param name="constraint"></param>
    /// <param name="column"></param>
    /// <param name="keyColumn">Partition key of table</param>
    /// <param name="referencedTable"></param>
    /// <param name="referencedColumn"></param>
    /// <param name="referencedKeyColumn">Partition key of referencedTable</param>
    /// <param name="setNull">ON DELETE SET NULL of column, else ON DELETE CASCADE</param>
    public void AddForeignKey (string table, string constraint, string column, string keyColumn,
      string referencedTable, string referencedColumn, string referencedKeyColumn, bool setNull)
    {
      CheckIdentifiers (table, constraint, column, keyColumn, referencedTable, referencedColumn, referencedKeyColumn);
      var onDelete = setNull ? $"SET NULL ({column})" : "CASCADE";
      m_database.ExecuteNonQuery ($"""
        ALTER TABLE public.{table} ADD CONSTRAINT {constraint}
          FOREIGN KEY ({column}, {keyColumn}) REFERENCES public.{referencedTable} ({referencedColumn}, {referencedKeyColumn})
          ON UPDATE CASCADE ON DELETE {onDelete}
        """);
    }

    /// <summary>
    /// Add a foreign key between the partitions of a same machine (or machine module, line) of two natively partitioned tables,
    /// for the existing partitions and for the future ones (see partitionforeignkey in the migration 2007).
    ///
    /// Prefer it to AddForeignKey when many tables reference the same one: the creation of a machine does not lock the partitions
    /// of the other machines, and the deletion of a row does not depend on the number of machines.
    ///
    /// The rows with an orphan reference, or a reference to another machine, are deleted if onDelete is CASCADE, else the reference is reset, with a warning
    /// </summary>
    /// <param name="table"></param>
    /// <param name="constraint"></param>
    /// <param name="column"></param>
    /// <param name="referencedTable"></param>
    /// <param name="referencedColumn"></param>
    /// <param name="onDelete">CASCADE, RESTRICT or SET NULL (of column only)</param>
    public void AddPartitionForeignKey (string table, string constraint, string column, string referencedTable, string referencedColumn, string onDelete)
    {
      CheckIdentifiers (table, constraint, column, referencedTable, referencedColumn);
      var reset = !onDelete.Equals ("CASCADE", StringComparison.Ordinal);
      var (action, result) = reset
        ? ($"UPDATE %1$s s SET {column} = NULL", "reference reset")
        : ("DELETE FROM %1$s s", "rows deleted");
      m_database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          v_key text;
          v_referencedkey text;
          v_count bigint;
        BEGIN
          SELECT keycolumn INTO STRICT v_key FROM public.nativepartitiontables WHERE tableid = 'public.{table}'::regclass;
          SELECT keycolumn INTO STRICT v_referencedkey FROM public.nativepartitiontables WHERE tableid = 'public.{referencedTable}'::regclass;
          EXECUTE format ('{action} WHERE s.{column} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM %2$s t WHERE t.{referencedColumn} = s.{column} AND t.%3$I = s.%4$I)',
                          'public.{table}', 'public.{referencedTable}', v_referencedkey, v_key);
          GET DIAGNOSTICS v_count = ROW_COUNT;
          IF v_count > 0 THEN
            RAISE WARNING 'np_convert: % rows of {table} reference a missing row of {referencedTable} with {column}: {result}', v_count;
          END IF;
        END
        $$
        """);
      // A table can't be altered while some checks of a deferred constraint are pending
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL IMMEDIATE");
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL DEFERRED");

      m_database.ExecuteNonQuery ($"""
        INSERT INTO public.partitionforeignkey (tablename, constraintname, columnname, referencedtable, referencedcolumn, ondelete)
        VALUES ('{table}', '{constraint}', '{column}', '{referencedTable}', '{referencedColumn}', '{onDelete}')
        """);
      m_database.ExecuteNonQuery ($"""
        SELECT sum (public.nativepartitionforeignkeys (tableid, keyid)) FROM public.nativepartitions WHERE tableid = 'public.{table}'::regclass
        """);
    }

    /// <summary>
    /// Drop a foreign key that was added by AddPartitionForeignKey
    /// </summary>
    /// <param name="table"></param>
    /// <param name="constraint"></param>
    public void DropPartitionForeignKey (string table, string constraint)
    {
      CheckIdentifiers (table, constraint);
      m_database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          v_partition regclass;
        BEGIN
          FOR v_partition IN SELECT partitionid FROM public.nativepartitions WHERE tableid = 'public.{table}'::regclass ORDER BY keyid LOOP
            EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT IF EXISTS {constraint}', v_partition);
          END LOOP;
          DELETE FROM public.partitionforeignkey WHERE tableschema = 'public' AND tablename = '{table}' AND constraintname = '{constraint}';
        END
        $$
        """);
    }

    /// <summary>
    /// Replace the references to a missing row (not enforced by pg_fkpart) by the reference to a default row, with a warning.
    /// To run before PartitionTable, that else deletes the rows with an orphan reference in a column that is not nullable
    /// </summary>
    /// <param name="table"></param>
    /// <param name="column"></param>
    /// <param name="referencedTable"></param>
    /// <param name="referencedColumn"></param>
    /// <param name="defaultId">Id of the default row in referencedTable. The migration fails if it is needed and does not exist</param>
    public void ReplaceOrphanReferences (string table, string column, string referencedTable, string referencedColumn, int defaultId)
    {
      CheckIdentifiers (table, column, referencedTable, referencedColumn);
      m_database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          v_count bigint;
        BEGIN
          UPDATE public.{table} t SET {column} = {defaultId}
           WHERE t.{column} IS NOT NULL
             AND NOT EXISTS (SELECT 1 FROM public.{referencedTable} f WHERE f.{referencedColumn} = t.{column});
          GET DIAGNOSTICS v_count = ROW_COUNT;
          IF v_count > 0 THEN
            IF NOT EXISTS (SELECT 1 FROM public.{referencedTable} WHERE {referencedColumn} = {defaultId}) THEN
              RAISE EXCEPTION 'np_convert: % rows of {table} reference a missing row of {referencedTable}, and the default one {defaultId} does not exist', v_count;
            END IF;
            RAISE WARNING 'np_convert: % rows of {table} reference a missing row of {referencedTable} with {column}: replaced by {defaultId}', v_count;
          END IF;
        END
        $$
        """);
      // A table can't be altered while some checks of a deferred constraint are pending
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL IMMEDIATE");
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL DEFERRED");
    }

    /// <summary>
    /// Replace the references of a summary table to some missing rows (not enforced by pg_fkpart) by a default row, or reset them,
    /// then merge the summaries that get the same key because of it, with a warning. To run before PartitionTable.
    /// The summaries without any orphan reference are not merged with each other
    /// </summary>
    /// <param name="table"></param>
    /// <param name="idColumn"></param>
    /// <param name="keyColumns">Key of a summary (a null value is equal to another one), with the columns of references</param>
    /// <param name="references">Referenced table, column (same name in both tables), id of the default row (null: reset the reference)</param>
    /// <param name="values">Other columns, with the aggregate that merges them</param>
    public void MergeOrphanReferences (string table, string idColumn, string[] keyColumns,
      (string Table, string Column, int? DefaultId)[] references, (string Column, string Expression)[] values)
    {
      CheckIdentifiers (table, idColumn);
      CheckIdentifiers (keyColumns);
      CheckIdentifiers (values.Select (v => v.Column).ToArray ());

      // The unique constraints that could be temporarily violated are deferred
      m_database.ExecuteNonQuery ("DROP TABLE IF EXISTS pg_temp.np_orphan");
      m_database.ExecuteNonQuery ("CREATE TEMP TABLE np_orphan (id bigint NOT NULL) ON COMMIT DROP");
      foreach (var reference in references) {
        CheckIdentifiers (reference.Table, reference.Column);
        var defaultId = reference.DefaultId.HasValue ? reference.DefaultId.Value.ToString () : "NULL";
        m_database.ExecuteNonQuery ($"""
          DO $$
          DECLARE
            v_count bigint;
          BEGIN
            WITH u AS (
              UPDATE public.{table} t SET {reference.Column} = {defaultId}
               WHERE t.{reference.Column} IS NOT NULL
                 AND NOT EXISTS (SELECT 1 FROM public.{reference.Table} f WHERE f.{reference.Column} = t.{reference.Column})
              RETURNING t.{idColumn})
            INSERT INTO pg_temp.np_orphan SELECT {idColumn} FROM u;
            GET DIAGNOSTICS v_count = ROW_COUNT;
            IF v_count > 0 THEN
              RAISE WARNING 'np_convert: % rows of {table} reference a missing row of {reference.Table}: replaced by {defaultId}', v_count;
            END IF;
          END
          $$
          """);
      }

      var keys = string.Join (", ", keyColumns);
      var aggregates = string.Join (", ", values.Select (v => $"{v.Expression} AS {v.Column}"));
      var assignments = string.Join (", ", values.Select (v => $"{v.Column} = m.{v.Column}"));
      m_database.ExecuteNonQuery ($"""
        DO $$
        DECLARE
          v_count bigint;
        BEGIN
          IF EXISTS (SELECT 1 FROM pg_temp.np_orphan) THEN
            CREATE TEMP TABLE np_merge ON COMMIT DROP AS
            SELECT min ({idColumn}) AS keptid, array_agg ({idColumn}) AS ids, {aggregates}
              FROM public.{table}
             GROUP BY {keys}
            HAVING count (*) > 1 AND bool_or ({idColumn} IN (SELECT id FROM pg_temp.np_orphan));
            DELETE FROM public.{table} t USING pg_temp.np_merge m WHERE t.{idColumn} = ANY (m.ids) AND t.{idColumn} <> m.keptid;
            GET DIAGNOSTICS v_count = ROW_COUNT;
            UPDATE public.{table} t SET {assignments} FROM pg_temp.np_merge m WHERE t.{idColumn} = m.keptid;
            DROP TABLE pg_temp.np_merge;
            IF v_count > 0 THEN
              RAISE WARNING 'np_convert: % rows of {table} are merged with another one that has now the same key', v_count;
            END IF;
          END IF;
          DROP TABLE pg_temp.np_orphan;
        END
        $$
        """);
      // A table can't be altered while some checks of a deferred constraint are pending
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL IMMEDIATE");
      m_database.ExecuteNonQuery ("SET CONSTRAINTS ALL DEFERRED");
    }

    static void CheckIdentifiers (params string[] names)
    {
      foreach (var name in names) {
        if (string.IsNullOrEmpty (name) || !IDENTIFIER_REGEX.IsMatch (name)) {
          log.Fatal ($"CheckIdentifiers: invalid SQL identifier {name}");
          throw new ArgumentException ($"Invalid SQL identifier {name}", nameof (names));
        }
      }
    }

    void CreateDependentFunctions ()
    {
      // Requests to run after the conversion, in this order
      m_database.ExecuteNonQuery ("""
        CREATE TEMP TABLE IF NOT EXISTS np_restore (id serial PRIMARY KEY, request text NOT NULL) ON COMMIT DROP
        """);

      m_database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION pg_temp.np_save_privileges (p_kind text, p_name text, p_owner oid, p_acl aclitem[])
        RETURNS void LANGUAGE sql AS
        $$
          INSERT INTO pg_temp.np_restore (request)
          SELECT format ('ALTER %s %s OWNER TO %I', p_kind, p_name, pg_get_userbyid (p_owner));
          -- PUBLIC can execute a new function by default
          INSERT INTO pg_temp.np_restore (request)
          SELECT format ('REVOKE ALL ON FUNCTION %s FROM PUBLIC', p_name) WHERE p_kind = 'FUNCTION' AND p_acl IS NOT NULL;
          INSERT INTO pg_temp.np_restore (request)
          SELECT format ('GRANT %s ON %s %s TO %s%s', a.privilege_type, CASE p_kind WHEN 'FUNCTION' THEN 'FUNCTION' ELSE 'TABLE' END, p_name,
                         CASE a.grantee WHEN 0 THEN 'PUBLIC' ELSE quote_ident (pg_get_userbyid (a.grantee)) END,
                         CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END)
            FROM aclexplode (p_acl) a
           WHERE a.grantee <> p_owner;
        $$
        """);

      // A view and a function can depend on each other in both ways (function on the row type of a view, view that uses a function):
      // they are processed together, in the order of their dependencies
      m_database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION pg_temp.np_save_dependents (p_table regclass)
        RETURNS void LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_dep record;
          v_name text;
        BEGIN
          CREATE TEMP TABLE np_dependent ON COMMIT DROP AS
          WITH RECURSIVE edge AS (
            -- view -> relation, type or function it uses
            SELECT DISTINCT 'pg_class'::regclass::oid AS classid, w.ev_class AS objid,
                   CASE d.refclassid WHEN 'pg_type'::regclass THEN 'pg_class'::regclass::oid ELSE d.refclassid END AS refclassid,
                   CASE d.refclassid WHEN 'pg_type'::regclass THEN y.typrelid ELSE d.refobjid END AS refobjid
              FROM pg_catalog.pg_depend d
              JOIN pg_catalog.pg_rewrite w ON w.oid = d.objid
              JOIN pg_catalog.pg_class c ON c.oid = w.ev_class AND c.relkind IN ('v', 'm')
              LEFT JOIN pg_catalog.pg_type y ON d.refclassid = 'pg_type'::regclass AND y.oid = d.refobjid
             WHERE d.classid = 'pg_rewrite'::regclass
               AND d.refclassid IN ('pg_class'::regclass, 'pg_type'::regclass, 'pg_proc'::regclass)
               AND NOT (d.refclassid = 'pg_class'::regclass AND d.refobjid = w.ev_class)
            UNION
            -- function -> relation of the row types (or array of row types) of its parameters and of its result, or relation in its body
            SELECT DISTINCT 'pg_proc'::regclass::oid, d.objid, 'pg_class'::regclass::oid,
                   CASE d.refclassid WHEN 'pg_type'::regclass THEN coalesce (nullif (y.typrelid, 0), e.typrelid) ELSE d.refobjid END
              FROM pg_catalog.pg_depend d
              LEFT JOIN pg_catalog.pg_type y ON d.refclassid = 'pg_type'::regclass AND y.oid = d.refobjid
              LEFT JOIN pg_catalog.pg_type e ON e.oid = y.typelem
             WHERE d.classid = 'pg_proc'::regclass AND d.refclassid IN ('pg_class'::regclass, 'pg_type'::regclass)
          ), dependent AS (
            SELECT e.classid, e.objid, 1 AS level
              FROM edge e WHERE e.refclassid = 'pg_class'::regclass AND e.refobjid = p_table
            UNION
            SELECT e.classid, e.objid, p.level + 1
              FROM dependent p JOIN edge e ON e.refclassid = p.classid AND e.refobjid = p.objid
             WHERE p.level < 100
          )
          SELECT classid, objid, max (level) AS level FROM dependent GROUP BY classid, objid;

          IF EXISTS (SELECT 1 FROM pg_temp.np_dependent WHERE level >= 100) THEN
            RAISE EXCEPTION 'np_save_dependents: circular dependencies on %', p_table;
          END IF;
          SELECT string_agg (c.oid::regclass::text, ', ') INTO v_name
            FROM pg_temp.np_dependent x JOIN pg_catalog.pg_class c ON x.classid = 'pg_class'::regclass AND c.oid = x.objid AND c.relkind = 'm';
          IF v_name IS NOT NULL THEN
            RAISE EXCEPTION 'np_save_dependents: the materialized views % use %, drop them before the upgrade and create them again after it', v_name, p_table;
          END IF;

          FOR r IN SELECT * FROM pg_temp.np_dependent ORDER BY level, classid, objid LOOP
            IF r.classid = 'pg_proc'::regclass THEN
              SELECT p.oid::regprocedure::text AS name, p.proowner AS owner, p.proacl AS acl, pg_get_functiondef (p.oid) AS def,
                     obj_description (p.oid, 'pg_proc') AS comment
                INTO STRICT v_dep FROM pg_catalog.pg_proc p WHERE p.oid = r.objid;
              INSERT INTO pg_temp.np_restore (request) VALUES (v_dep.def);
              PERFORM pg_temp.np_save_privileges ('FUNCTION', v_dep.name, v_dep.owner, v_dep.acl);
              IF v_dep.comment IS NOT NULL THEN
                INSERT INTO pg_temp.np_restore (request) VALUES (format ('COMMENT ON FUNCTION %s IS %L', v_dep.name, v_dep.comment));
              END IF;
            ELSE
              SELECT format ('%I.%I', n.nspname, c.relname) AS name, c.relowner AS owner, c.relacl AS acl, c.reloptions, pg_get_viewdef (c.oid) AS def,
                     obj_description (c.oid, 'pg_class') AS comment
                INTO STRICT v_dep FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace WHERE c.oid = r.objid;
              INSERT INTO pg_temp.np_restore (request)
              VALUES (format ('CREATE VIEW %s %s AS %s', v_dep.name, 'WITH (' || array_to_string (v_dep.reloptions, ', ') || ')', v_dep.def));
              PERFORM pg_temp.np_save_privileges ('VIEW', v_dep.name, v_dep.owner, v_dep.acl);
              IF v_dep.comment IS NOT NULL THEN
                INSERT INTO pg_temp.np_restore (request) VALUES (format ('COMMENT ON VIEW %s IS %L', v_dep.name, v_dep.comment));
              END IF;
              INSERT INTO pg_temp.np_restore (request)
              SELECT format ('COMMENT ON COLUMN %s.%I IS %L', v_dep.name, a.attname, col_description (a.attrelid, a.attnum))
                FROM pg_catalog.pg_attribute a WHERE a.attrelid = r.objid AND a.attnum > 0 AND col_description (a.attrelid, a.attnum) IS NOT NULL;
              PERFORM pg_temp.np_save_rules_triggers (r.objid);
            END IF;
          END LOOP;

          FOR r IN SELECT * FROM pg_temp.np_dependent ORDER BY level DESC, classid, objid LOOP
            IF r.classid = 'pg_proc'::regclass THEN
              EXECUTE format ('DROP FUNCTION %s', r.objid::regprocedure);
            ELSE
              EXECUTE format ('DROP VIEW %s', r.objid::regclass);
            END IF;
          END LOOP;
          DROP TABLE pg_temp.np_dependent;
        END
        $$
        """);

      m_database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION pg_temp.np_save_rules_triggers (p_relation oid)
        RETURNS void LANGUAGE sql AS
        $$
          INSERT INTO pg_temp.np_restore (request)
          SELECT pg_get_ruledef (w.oid) FROM pg_catalog.pg_rewrite w WHERE w.ev_class = p_relation AND w.rulename <> '_RETURN' ORDER BY w.rulename;
          -- The trigger of pg_fkpart is not kept
          INSERT INTO pg_temp.np_restore (request)
          SELECT pg_get_triggerdef (g.oid) FROM pg_catalog.pg_trigger g JOIN pg_catalog.pg_proc p ON p.oid = g.tgfoid JOIN pg_catalog.pg_class c ON c.oid = g.tgrelid
           WHERE g.tgrelid = p_relation AND NOT g.tgisinternal AND p.proname <> c.relname || '_child_insert' ORDER BY g.tgname;
        $$
        """);

      m_database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION pg_temp.np_restore_all ()
        RETURNS void LANGUAGE plpgsql AS
        $$
        DECLARE
          r record;
          v_check text := current_setting ('check_function_bodies');
        BEGIN
          -- The body of a function may use another function on the row type, for example cncalarmcolor and cncalarmseverityid:
          -- this dependency is not in the catalog, the order may be wrong
          PERFORM set_config ('check_function_bodies', 'off', TRUE);
          FOR r IN SELECT request FROM pg_temp.np_restore ORDER BY id LOOP
            EXECUTE r.request;
          END LOOP;
          PERFORM set_config ('check_function_bodies', v_check, TRUE);
          DELETE FROM pg_temp.np_restore;
        END
        $$
        """);
    }

    void CreateConvertFunction ()
    {
      m_database.ExecuteNonQuery ("""
        CREATE OR REPLACE FUNCTION pg_temp.np_convert (p_table text, p_key text, p_id text, p_native boolean, p_uniques text[])
        RETURNS void LANGUAGE plpgsql AS
        $$
        DECLARE
          v_table regclass := to_regclass (format ('public.%I', p_table));
          v_old_name text := p_table || '__old';
          v_old regclass;
          v_kind "char";
          v_pgfkpart boolean := FALSE;
          v_owner name;
          v_keytable text;
          v_keytablecolumn text;
          v_pkey text;
          v_ids integer[];
          v_id integer;
          v_count bigint;
          v_def text;
          r record;
        BEGIN
          IF v_table IS NULL THEN
            RAISE WARNING 'np_convert: table % does not exist, skipped', p_table;
            RETURN;
          END IF;
          SELECT relkind INTO v_kind FROM pg_catalog.pg_class WHERE oid = v_table;
          IF p_native = (v_kind = 'p') THEN
            RAISE NOTICE 'np_convert: table % is already converted, skipped', p_table;
            RETURN;
          END IF;
          EXECUTE format ('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE', v_table);

          -- 1. Checks
          IF p_native AND to_regclass ('pgfkpart.partition') IS NOT NULL THEN
            EXECUTE 'SELECT EXISTS (SELECT 1 FROM pgfkpart.partition WHERE table_schema = ''public'' AND table_name = $1)' INTO v_pgfkpart USING p_table;
          END IF;
          IF EXISTS (SELECT 1 FROM pg_catalog.pg_inherits WHERE inhrelid = v_table) THEN
            RAISE EXCEPTION 'np_convert: % inherits from another table', p_table;
          END IF;
          IF p_native AND NOT v_pgfkpart AND EXISTS (SELECT 1 FROM pg_catalog.pg_inherits WHERE inhparent = v_table) THEN
            RAISE EXCEPTION 'np_convert: % has some child tables, but is not partitioned by pg_fkpart', p_table;
          END IF;
          IF EXISTS (SELECT 1 FROM pg_catalog.pg_attribute WHERE attrelid = v_table AND attnum > 0 AND attgenerated <> '') THEN
            RAISE EXCEPTION 'np_convert: the generated columns of % are not supported', p_table;
          END IF;
          IF v_pgfkpart THEN
            EXECUTE format ('SELECT count(*) FROM ONLY %s', v_table) INTO v_count;
            IF v_count > 0 THEN
              RAISE EXCEPTION 'np_convert: % rows of % are not in a partition (SELECT * FROM ONLY %), move or delete them first', v_count, p_table, p_table;
            END IF;
          END IF;
          IF p_native AND EXISTS (SELECT 1 FROM public.partitionedtable
                                   WHERE tableschema = 'public' AND tablename = p_table AND (datecolumn IS NOT NULL OR keycolumn <> p_key)) THEN
            RAISE EXCEPTION 'np_convert: the criteria of % in partitionedtable (another key, or a second level by date) are not supported', p_table;
          END IF;
          -- Same choice of the key table as in the view nativepartitiontables
          SELECT kc.relname, ka.attname INTO v_keytable, v_keytablecolumn
            FROM pg_catalog.pg_constraint f
            JOIN pg_catalog.pg_attribute a ON a.attrelid = f.conrelid AND f.conkey = ARRAY[a.attnum] AND a.attname = p_key
            JOIN pg_catalog.pg_class kc ON kc.oid = f.confrelid
            JOIN pg_catalog.pg_attribute ka ON ka.attrelid = kc.oid AND ka.attnum = f.confkey[1]
           WHERE f.contype = 'f' AND f.conrelid = v_table AND kc.relname IN ('machine', 'monitoredmachine', 'machinemodule', 'linetable')
           ORDER BY (kc.relname = (SELECT d.keytable FROM public.partitionedtable d WHERE d.tableschema = 'public' AND d.tablename = p_table)) DESC NULLS LAST,
                    kc.relname DESC LIMIT 1;
          IF NOT FOUND THEN
            RAISE EXCEPTION 'np_convert: no foreign key from %.% to its key table', p_table, p_key;
          END IF;

          -- 2. Foreign keys that reference the table, except the foreign keys between the partitions of pg_fkpart
          FOR r IN SELECT conname, conrelid::regclass AS relation FROM pg_catalog.pg_constraint
                    WHERE contype = 'f' AND confrelid = v_table AND conparentid = 0 LOOP
            RAISE WARNING 'np_convert: the foreign key % of % is dropped, because it references % without the partition key', r.conname, r.relation, p_table;
            EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT %I', r.relation, r.conname);
          END LOOP;

          -- 3. Definitions to keep
          SELECT conname INTO STRICT v_pkey FROM pg_catalog.pg_constraint WHERE conrelid = v_table AND contype = 'p';
          CREATE TEMP TABLE np_index ON COMMIT DROP AS
          SELECT i.relname::text AS name, replace (pg_get_indexdef (x.indexrelid), ' ON ONLY ', ' ON ') AS def,
                 x.indisunique AS isunique, c.contype::text AS contype, pg_get_constraintdef (c.oid) AS constraintdef
            FROM pg_catalog.pg_index x
            JOIN pg_catalog.pg_class i ON i.oid = x.indexrelid
            LEFT JOIN pg_catalog.pg_constraint c ON c.conindid = x.indexrelid AND c.conrelid = v_table AND c.contype IN ('u', 'x')
           WHERE x.indrelid = v_table AND NOT x.indisprimary;
          IF v_pgfkpart THEN
            EXECUTE 'INSERT INTO pg_temp.np_index
                     SELECT p.index_name, p.index_def, p.index_isunique,
                            CASE WHEN p.constraint_def IS NULL THEN NULL WHEN p.index_isexclusion THEN ''x'' ELSE ''u'' END, p.constraint_def
                       FROM pgfkpart.parentindex p
                      WHERE p.table_schema = ''public'' AND p.table_name = $1 AND NOT p.index_isprimary
                        AND p.index_name NOT IN (SELECT name FROM pg_temp.np_index)' USING p_table;
          END IF;
          IF p_native THEN
            SELECT string_agg (name, ', ') INTO v_def FROM pg_temp.np_index
             WHERE isunique AND contype IS NULL AND substring (def FROM ' USING .*') !~ ('\m' || p_key || '\M');
            IF v_def IS NOT NULL THEN
              RAISE EXCEPTION 'np_convert: the unique indexes % of % do not include %', v_def, p_table, p_key;
            END IF;
          END IF;
          CREATE TEMP TABLE np_fk ON COMMIT DROP AS
          SELECT f.conname AS name, replace (pg_get_constraintdef (f.oid), ' NOT VALID', '') AS def,
                 a.attname AS columnname, a.attnotnull AS isnotnull, f.confrelid::regclass AS foreigntable, fa.attname AS foreigncolumn
            FROM pg_catalog.pg_constraint f
            JOIN pg_catalog.pg_attribute a ON a.attrelid = f.conrelid AND a.attnum = f.conkey[1]
            JOIN pg_catalog.pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = f.confkey[1]
           WHERE f.conrelid = v_table AND f.contype = 'f' AND f.conparentid = 0 AND cardinality (f.conkey) = 1;

          DELETE FROM pg_temp.np_restore;
          SELECT relowner, relacl, obj_description (oid, 'pg_class') AS comment INTO STRICT r FROM pg_catalog.pg_class WHERE oid = v_table;
          PERFORM pg_temp.np_save_privileges ('TABLE', format ('public.%I', p_table), r.relowner, r.relacl);
          IF r.comment IS NOT NULL THEN
            INSERT INTO pg_temp.np_restore (request) VALUES (format ('COMMENT ON TABLE public.%I IS %L', p_table, r.comment));
          END IF;
          PERFORM pg_temp.np_save_rules_triggers (v_table);
          PERFORM pg_temp.np_save_dependents (v_table);

          -- 4. New table
          EXECUTE format ('ALTER TABLE public.%I RENAME TO %I', p_table, v_old_name);
          v_old := v_table;
          EXECUTE format ('CREATE TABLE public.%I (LIKE %s INCLUDING ALL EXCLUDING INDEXES) %s', p_table, v_old,
                          CASE WHEN p_native THEN format ('PARTITION BY LIST (%I)', p_key) ELSE '' END);
          v_table := format ('public.%I', p_table)::regclass;
          -- A sequence must have the same owner as its table. The user of the upgrade may be another super user
          SELECT pg_get_userbyid (relowner) INTO STRICT v_owner FROM pg_catalog.pg_class WHERE oid = v_old;
          EXECUTE format ('ALTER TABLE %s OWNER TO %I', v_table, v_owner);
          IF p_native THEN
            EXECUTE format ('ALTER TABLE %s ALTER COLUMN %I SET NOT NULL', v_table, p_key);
          END IF;
          -- The sequences would be dropped with the old table
          FOR r IN SELECT d.objid::regclass AS sequence, a.attname
                     FROM pg_catalog.pg_depend d
                     JOIN pg_catalog.pg_class s ON s.oid = d.objid AND s.relkind = 'S'
                     JOIN pg_catalog.pg_attribute a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid
                    WHERE d.classid = 'pg_class'::regclass AND d.refclassid = 'pg_class'::regclass AND d.refobjid = v_old AND d.deptype = 'a' LOOP
            EXECUTE format ('ALTER SEQUENCE %s OWNED BY %s.%I', r.sequence, v_table, r.attname);
          END LOOP;

          -- 5. Data
          EXECUTE format ('SELECT array_agg (%I ORDER BY %I) FROM public.%I', v_keytablecolumn, v_keytablecolumn, v_keytable) INTO v_ids;
          v_ids := coalesce (v_ids, ARRAY[]::integer[]);
          IF v_pgfkpart THEN
            FOR r IN SELECT f.conname, f.conrelid::regclass AS relation
                       FROM pg_catalog.pg_constraint f
                      WHERE f.contype = 'f'
                        AND (f.conrelid IN (SELECT inhrelid FROM pg_catalog.pg_inherits WHERE inhparent = v_old)
                             OR f.confrelid IN (SELECT inhrelid FROM pg_catalog.pg_inherits WHERE inhparent = v_old)) LOOP
              EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT %I', r.relation, r.conname);
            END LOOP;
            FOR r IN SELECT c.oid, c.oid::regclass AS partition, c.relname, substring (c.relname FROM '_p(\d+)$')::integer AS id
                       FROM pg_catalog.pg_inherits i JOIN pg_catalog.pg_class c ON c.oid = i.inhrelid
                      WHERE i.inhparent = v_old ORDER BY 4 LOOP
              IF r.relname <> p_table || '_p' || r.id OR r.id IS NULL THEN
                RAISE EXCEPTION 'np_convert: unexpected partition % of %', r.partition, p_table;
              END IF;
              IF NOT r.id = ANY (v_ids) THEN
                EXECUTE format ('SELECT count(*) FROM %s', r.partition) INTO v_count;
                RAISE WARNING 'np_convert: % is dropped with its % rows, because % % does not exist any more', r.partition, v_count, v_keytable, r.id;
                EXECUTE format ('DROP TABLE %s', r.partition);
                CONTINUE;
              END IF;
              EXECUTE format ('ALTER TABLE %s NO INHERIT %s', r.partition, v_old);
              -- ATTACH does not re-use an exclusion constraint, and a table can't have two primary keys
              FOR v_def IN SELECT c.conname FROM pg_catalog.pg_constraint c
                            WHERE c.conrelid = r.oid
                              AND (c.contype IN ('p', 'x')
                                   OR (c.contype = 'u' AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_attribute a
                                                                        WHERE a.attrelid = r.oid AND a.attname = p_key AND a.attnum = ANY (c.conkey)))) LOOP
                EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT %I', r.partition, v_def);
              END LOOP;
              -- The check constraint of pg_fkpart avoids to scan the partition
              EXECUTE format ('ALTER TABLE %s ATTACH PARTITION %s FOR VALUES IN (%s)', v_table, r.partition, r.id);
              EXECUTE format ('ALTER TABLE %s DROP CONSTRAINT IF EXISTS %I', r.partition, left ('__' || r.relname || '_check', 63));
            END LOOP;
          ELSE
            IF p_native THEN
              IF to_regnamespace ('pgfkpart') IS NULL THEN
                CREATE SCHEMA pgfkpart;
              END IF;
              FOREACH v_id IN ARRAY v_ids LOOP
                EXECUTE format ('CREATE TABLE pgfkpart.%I PARTITION OF %s FOR VALUES IN (%s)', p_table || '_p' || v_id, v_table, v_id);
              END LOOP;
            END IF;
            EXECUTE format ('INSERT INTO %s SELECT * FROM %s', v_table, v_old);
          END IF;
          EXECUTE format ('DROP TABLE %s', v_old);
          IF v_pgfkpart THEN
            EXECUTE format ('DROP FUNCTION IF EXISTS public.%I ()', p_table || '_child_insert');
            EXECUTE 'DELETE FROM pgfkpart.partforeignkey WHERE (table_schema = ''public'' AND table_name = $1) OR (foreign_table_schema = ''public'' AND foreign_table_name = $1)' USING p_table;
            EXECUTE 'DELETE FROM pgfkpart.parentindex WHERE table_schema = ''public'' AND table_name = $1' USING p_table;
            EXECUTE 'DELETE FROM pgfkpart.partition WHERE table_schema = ''public'' AND table_name = $1' USING p_table;
          END IF;

          -- 6. Orphan references: pg_fkpart does not enforce the foreign keys to the tables that are not partitioned.
          -- Before the constraints are created, so that there is no pending trigger event
          IF v_pgfkpart THEN
            FOR r IN SELECT * FROM pg_temp.np_fk WHERE columnname <> p_key ORDER BY name LOOP
              EXECUTE format (CASE WHEN r.isnotnull THEN 'DELETE FROM %1$s t' ELSE 'UPDATE %1$s t SET %2$I = NULL' END
                              || ' WHERE t.%2$I IS NOT NULL AND NOT EXISTS (SELECT 1 FROM %3$s f WHERE f.%4$I = t.%2$I)',
                              v_table, r.columnname, r.foreigntable, r.foreigncolumn);
              GET DIAGNOSTICS v_count = ROW_COUNT;
              IF v_count > 0 THEN
                RAISE WARNING 'np_convert: % rows of % reference a missing row of % with %: %', v_count, p_table, r.foreigntable, r.columnname,
                  CASE WHEN r.isnotnull THEN 'rows deleted' ELSE 'reference reset' END;
              END IF;
            END LOOP;
          END IF;

          -- 7. Indexes and constraints: the existing indexes of the partitions are re-used
          EXECUTE format ('ALTER TABLE %s ADD CONSTRAINT %I PRIMARY KEY (%s)', v_table, v_pkey,
                          CASE WHEN p_native AND p_id <> p_key THEN format ('%I, %I', p_id, p_key) ELSE quote_ident (p_id) END);
          FOR r IN SELECT * FROM pg_temp.np_index ORDER BY name LOOP
            IF r.contype IS NULL THEN
              EXECUTE r.def;
            ELSE
              v_def := r.constraintdef;
              IF r.contype = 'u' AND p_native AND v_def !~ ('\m' || p_key || '\M') THEN
                v_def := regexp_replace (v_def, '\)', ', ' || quote_ident (p_key) || ')');
              ELSIF r.contype = 'u' AND NOT p_native AND r.name = ANY (p_uniques) THEN
                v_def := replace (v_def, ', ' || quote_ident (p_key) || ')', ')');
              END IF;
              EXECUTE format ('ALTER TABLE %s ADD CONSTRAINT %I %s', v_table, r.name, v_def);
            END IF;
          END LOOP;
          FOR r IN SELECT * FROM pg_temp.np_fk ORDER BY name LOOP
            EXECUTE format ('ALTER TABLE %s ADD CONSTRAINT %I %s', v_table, r.name, r.def);
          END LOOP;
          DROP TABLE pg_temp.np_index;
          DROP TABLE pg_temp.np_fk;

          -- 8. Missing partitions
          IF p_native THEN
            FOREACH v_id IN ARRAY v_ids LOOP
              PERFORM public.nativepartitioncreate (v_table, v_id);
            END LOOP;
            FOR r IN SELECT i.inhrelid::regclass AS partition FROM pg_catalog.pg_inherits i JOIN pg_catalog.pg_class c ON c.oid = i.inhrelid
                      WHERE i.inhparent = v_table AND pg_get_userbyid (c.relowner) <> v_owner LOOP
              EXECUTE format ('ALTER TABLE %s OWNER TO %I', r.partition, v_owner);
            END LOOP;
          END IF;

          PERFORM pg_temp.np_restore_all ();
          EXECUTE format ('ANALYZE %s', v_table);
        END
        $$
        """);
    }
  }
}
