// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
#if !NET40
using System.Threading;
using System.Threading.Tasks;
#endif
using Lemoine.Core.Log;

namespace Lemoine.Core.ExceptionManagement
{
  /// <summary>
  /// Run again a whole database transaction that failed because of a concurrent transaction:
  /// deadlock, lock that is not available or serialization failure.
  ///
  /// With these errors, the transaction was rolled back for sure, so it can be safely run again.
  /// The other temporary errors are not retried: after a connection error during the commit for example,
  /// the transaction may have been committed, and a new row would be created twice
  ///
  /// The action must open its own session and transaction, and must not keep any state from a failed attempt
  /// </summary>
  public static class LockFailureRetry
  {
    static readonly ILog log = LogManager.GetLogger (typeof (LockFailureRetry).FullName);

    static readonly string MAX_ATTEMPTS_KEY = "Database.LockFailureRetry.MaxAttempts";
    static readonly int MAX_ATTEMPTS_DEFAULT = 3;

    static readonly string DELAY_KEY = "Database.LockFailureRetry.Delay";
    static readonly TimeSpan DELAY_DEFAULT = TimeSpan.FromSeconds (1);

    /// <summary>
    /// Is it an error because of a concurrent transaction, after which the transaction is rolled back for sure?
    /// </summary>
    /// <param name="ex">not null</param>
    /// <returns></returns>
    public static bool IsLockFailure (Exception ex)
    {
      if (!ExceptionTest.IsDatabaseException (ex, out var details)) {
        return false;
      }
      switch (details.Code) {
      case "40001": // serialization_failure
      case "40P01": // deadlock_detected
      case "55P03": // lock_not_available (lock_timeout)
        return true;
      default:
        return false;
      }
    }

    /// <summary>
    /// Run a transaction, several times if needed
    ///
    /// Use it only when the caller is synchronous, else use RunAsync
    /// </summary>
    /// <param name="action">not null, whole transaction</param>
    public static void Run (Action action)
    {
      for (int attempt = 1; ; ++attempt) {
        try {
          action ();
          return;
        }
        catch (Exception ex) when (IsRetryRequired (ex, attempt)) {
          System.Threading.Thread.Sleep (GetDelay (attempt));
        }
      }
    }

#if !NET40
    /// <summary>
    /// Run a transaction, several times if needed
    /// </summary>
    /// <param name="action">not null, whole transaction</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public static async Task<T> RunAsync<T> (Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
      for (int attempt = 1; ; ++attempt) {
        try {
          return await action ();
        }
        catch (Exception ex) when (IsRetryRequired (ex, attempt)) {
          await Task.Delay (GetDelay (attempt), cancellationToken);
        }
      }
    }
#endif

    static bool IsRetryRequired (Exception ex, int attempt)
    {
      if (!IsLockFailure (ex)) {
        return false;
      }
      var maxAttempts = Lemoine.Info.ConfigSet.LoadAndGet (MAX_ATTEMPTS_KEY, MAX_ATTEMPTS_DEFAULT);
      if (maxAttempts <= attempt) {
        log.Error ($"IsRetryRequired: lock failure at attempt {attempt}/{maxAttempts}, give up", ex);
        return false;
      }
      log.Warn ($"IsRetryRequired: lock failure at attempt {attempt}/{maxAttempts}, try again", ex);
      return true;
    }

    static TimeSpan GetDelay (int attempt) =>
      TimeSpan.FromTicks (attempt * Lemoine.Info.ConfigSet.LoadAndGet (DELAY_KEY, DELAY_DEFAULT).Ticks);
  }
}
