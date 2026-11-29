// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lemoine.Core.Log;

namespace Lemoine.Database.Persistent
{
  /// <summary>
  /// Rows of the database that reference an item through a foreign key,
  /// for example to delete an item only when it is not used any more.
  ///
  /// The referencing tables are read from the foreign keys of the database,
  /// so that a table that is added later (by a plugin too) is taken into account
  /// </summary>
  public static class ForeignKeyReferences
  {
    static readonly ILog log = LogManager.GetLogger (typeof (ForeignKeyReferences));

    // Single-column foreign keys only, without the copies of a foreign key in the partitions
    const string FOREIGN_KEYS_SQL = """
      SELECT CAST (n.nspname AS text), CAST (cl.relname AS text), CAST (a.attname AS text)
      FROM pg_constraint c
      JOIN pg_class cl ON cl.oid = c.conrelid
      JOIN pg_namespace n ON n.oid = cl.relnamespace
      JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = c.conkey[1]
      WHERE c.contype = 'f'
        AND c.conparentid = 0
        AND array_length (c.conkey, 1) = 1
        AND c.confrelid = to_regclass (:tablename)
      ORDER BY cl.relname, a.attname
      """;

    static string Quote (string identifier) => $"\"{identifier.Replace ("\"", "\"\"")}\"";

    /// <summary>
    /// Tables whose rows reference an item by its id, with their number of rows. To call in a transaction
    /// </summary>
    /// <param name="table">referenced table, for example company (not null)</param>
    /// <param name="id">id (primary key) of the item</param>
    /// <param name="ignoredTables">referencing tables that are not considered, for example the tables whose rows are deleted with the item</param>
    /// <returns>(table, number of rows), empty if the item is not referenced</returns>
    public static async Task<IList<(string Table, long Count)>> FindAsync (string table, int id, params string[] ignoredTables)
    {
      if (table is null) {
        log.Fatal ("FindAsync: table is null");
        throw new ArgumentNullException (nameof (table));
      }
      var session = NHibernateHelper.GetCurrentSession ();
      var foreignKeys = await session.CreateSQLQuery (FOREIGN_KEYS_SQL)
        .SetParameter ("tablename", table)
        .ListAsync<object[]> ();
      var result = new List<(string, long)> ();
      foreach (var foreignKey in foreignKeys) {
        var (schema, referencingTable, column) = ((string)foreignKey[0], (string)foreignKey[1], (string)foreignKey[2]);
        if (ignoredTables.Contains (referencingTable, StringComparer.InvariantCultureIgnoreCase)) {
          continue;
        }
        var count = Convert.ToInt64 (await session
          .CreateSQLQuery ($"SELECT count(*) FROM {Quote (schema)}.{Quote (referencingTable)} WHERE {Quote (column)} = :id")
          .SetParameter ("id", id)
          .UniqueResultAsync ());
        if (0 < count) {
          result.Add ((referencingTable, count));
        }
      }
      if (log.IsDebugEnabled) {
        log.Debug ($"FindAsync: {table} {id} referenced by {string.Join (", ", result)}");
      }
      return result;
    }
  }
}
