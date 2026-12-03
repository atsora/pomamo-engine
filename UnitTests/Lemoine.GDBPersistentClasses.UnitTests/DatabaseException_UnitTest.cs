// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Core.Log;
using Lemoine.GDBUtils;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// Unit tests for the class <see cref="DatabaseException"/>
  /// </summary>
  [TestFixture]
  public class DatabaseException_UnitTest
  {
    static readonly ILog log = LogManager.GetLogger (typeof (DatabaseException_UnitTest).FullName);

    /// <summary>
    /// Exception raised by Npgsql when the connection pool is exhausted:
    /// the inner TimeoutException was not thrown and has no stack trace
    /// </summary>
    static Npgsql.NpgsqlException CreateConnectionPoolExhaustedException () =>
      new Npgsql.NpgsqlException ("The connection pool has been exhausted, either raise MaxPoolSize (currently 50) or Timeout (currently 15 seconds)", new TimeoutException ());

    /// <summary>
    /// An exhausted connection pool is not a database connection error (the database is reachable)
    /// </summary>
    [Test]
    public void ConnectionPoolExhausted_NotDatabaseConnectionError ()
    {
      var databaseException = new DatabaseException ();
      var ex = CreateConnectionPoolExhaustedException ();
      Assert.That (ex.InnerException.StackTrace, Is.Null);
      Assert.That (databaseException.IsDatabaseConnectionError (ex, log), Is.False);
    }

    /// <summary>
    /// An exhausted connection pool is a temporary error: the request may succeed later
    /// </summary>
    [Test]
    public void ConnectionPoolExhausted_TemporaryWithDelay ()
    {
      var databaseException = new DatabaseException ();
      var ex = CreateConnectionPoolExhaustedException ();
      Assert.That (databaseException.IsTemporaryWithDelay (ex, log), Is.True);
      Assert.That (databaseException.IsTemporaryWithDelay (ex, null), Is.True);
    }

    /// <summary>
    /// Wrapped in another exception (for example by NHibernate),
    /// the exhausted connection pool is still not considered as a database connection error
    /// when the inner exceptions are inspected
    /// </summary>
    [Test]
    public void ConnectionPoolExhausted_WrappedNotDatabaseConnectionError ()
    {
      var databaseException = new DatabaseException ();
      var ex = new Exception ("could not execute query", CreateConnectionPoolExhaustedException ());
      Assert.That (databaseException.IsDatabaseConnectionError (ex, log), Is.False);
    }

    /// <summary>
    /// Other connection errors are still recognized
    /// </summary>
    [Test]
    public void BrokenConnection_DatabaseConnectionError ()
    {
      var databaseException = new DatabaseException ();
      var ex = new Npgsql.NpgsqlException ("Exception while reading from stream", new System.IO.IOException ("Unable to read data from the transport connection"));
      Assert.That (databaseException.IsDatabaseConnectionError (ex, log), Is.True);
    }
  }
}
