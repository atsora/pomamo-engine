// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Lemoine.Core.ExceptionManagement;
using Lemoine.Database.Persistent;
using Lemoine.ModelDAO;
using NUnit.Framework;

namespace Lemoine.GDBPersistentClasses.UnitTests
{
  /// <summary>
  /// <see cref="LockFailureRetry"/> with the errors that are really raised by PostgreSQL and NHibernate
  /// </summary>
  [TestFixture]
  public class LockFailureRetry_UnitTest
  {
    static readonly string DELAY_KEY = "Database.LockFailureRetry.Delay";

    string previousDSNName;

    [OneTimeSetUp]
    public void Init ()
    {
      previousDSNName = System.Environment.GetEnvironmentVariable ("DefaultDSNName");
      System.Environment.SetEnvironmentVariable ("DefaultDSNName", Lemoine.Info.Constants.DEFAULT_DSN_UNIT_TEST_NAME);
      ModelDAOHelper.ModelFactory = new GDBPersistentClassFactory ();
      Lemoine.Info.ConfigSet.ForceValue (DELAY_KEY, TimeSpan.FromMilliseconds (1));
    }

    [OneTimeTearDown]
    public void Dispose ()
    {
      Lemoine.Info.ConfigSet.ResetForceValues ();
      if (previousDSNName != null) {
        System.Environment.SetEnvironmentVariable ("DefaultDSNName", previousDSNName);
      }
    }

    /// <summary>
    /// Deadlock, lock timeout, serialization failure: the transaction is run again
    /// </summary>
    [TestCase ("40P01")]
    [TestCase ("55P03")]
    [TestCase ("40001")]
    public async Task TestRetryAsync (string sqlState)
    {
      int attempts = 0;
      Action action = () => RunTransaction (++attempts < 3 ? sqlState : null);

      LockFailureRetry.Run (action);
      Assert.That (attempts, Is.EqualTo (3));

      attempts = 0;
      var result = await LockFailureRetry.RunAsync (() => {
        action ();
        return Task.FromResult (attempts);
      });
      Assert.That (result, Is.EqualTo (3));
    }

    /// <summary>
    /// The exception is thrown after the last attempt
    /// </summary>
    [Test]
    public void TestGiveUp ()
    {
      int attempts = 0;
      var ex = Assert.Catch (() => LockFailureRetry.Run (() => {
        ++attempts;
        RunTransaction ("40P01");
      }));
      Assert.Multiple (() => {
        Assert.That (attempts, Is.EqualTo (3));
        Assert.That (LockFailureRetry.IsLockFailure (ex), Is.True);
      });
    }

    /// <summary>
    /// No other attempt after another error: unique violation, connection failure, not a database error
    /// </summary>
    [TestCase ("23505")]
    [TestCase ("08006")]
    [TestCase ("")]
    public void TestNoRetry (string sqlState)
    {
      int attempts = 0;
      Assert.Catch (() => LockFailureRetry.Run (() => {
        ++attempts;
        if (string.IsNullOrEmpty (sqlState)) {
          throw new InvalidOperationException ();
        }
        RunTransaction (sqlState);
      }));
      Assert.That (attempts, Is.EqualTo (1));
    }

    static void RunTransaction (string sqlState)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        if (sqlState is not null) {
          NHibernateHelper.GetCurrentSession ()
            .CreateSQLQuery ($"DO $$ BEGIN RAISE EXCEPTION USING ERRCODE = '{sqlState}', MESSAGE = 'test'; END $$")
            .ExecuteUpdate ();
        }
        transaction.Commit ();
      }
    }
  }
}
