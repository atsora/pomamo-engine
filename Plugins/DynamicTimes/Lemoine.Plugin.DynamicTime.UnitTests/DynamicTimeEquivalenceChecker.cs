// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Extensions.ExtensionsProvider;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Extensions.Extension;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Check <see cref="IDynamicTimeExtension.AreEquivalent"/> against the results that are finally returned by the dynamic time
  ///
  /// A scenario is made of several steps. The data that is known at each step is created from scratch
  /// in a transaction that is rolled back, and all the results are known at the last step.
  /// An answer Yes or No that is given at any step must be confirmed by the results of the last step
  /// </summary>
  internal class DynamicTimeEquivalenceChecker
  {
    /// <summary>
    /// Additional extensions to register
    /// </summary>
    public IEnumerable<Type> ExtensionTypes { get; set; } = new List<Type> ();

    /// <summary>
    /// Number of steps
    /// </summary>
    public int Steps { get; set; }

    /// <summary>
    /// Create the data that is known at the specified step (from 1 to Steps)
    /// </summary>
    public Action<IMonitoredMachine, int> SetUp { get; set; }

    /// <summary>
    /// Create the extension and initialize it
    /// </summary>
    public Func<IMonitoredMachine, IDynamicTimeExtension> Create { get; set; }

    /// <summary>
    /// Ranges to compare
    /// </summary>
    public IList<UtcDateTimeRange> Ranges { get; set; }

    /// <summary>
    /// Is the answer Yes expected at least once, before the results are known ?
    ///
    /// false for the dynamic times that never return a hint after the start: they answer Pending until the results are known
    /// </summary>
    public bool YesBeforeResult { get; set; } = true;

    /// <summary>
    /// Check also a result that is known at a step does not change afterwards
    /// </summary>
    public bool CheckResults { get; set; } = true;

    public void Check ()
    {
      var answers = new List<(int Step, int I, int J, DynamicTimeEquivalence Answer, bool Known)> ();
      string[] results = null;
      var stepResults = new List<string[]> ();
      for (int step = 1; step <= this.Steps; ++step) {
        RunStep (step, extension => {
          results = this.Ranges.Select (r => GetResult (extension, r)).ToArray ();
          stepResults.Add (results);
          TestContext.Out.WriteLine ($"step {step}: " + string.Join (" | ", this.Ranges.Zip (results, (r, x) => $"{r} => {x}")));
          for (int i = 0; i < this.Ranges.Count; ++i) {
            for (int j = i + 1; j < this.Ranges.Count; ++j) {
              if (!this.Ranges[i].Lower.Equals (this.Ranges[j].Lower) && !this.Ranges[i].Upper.Equals (this.Ranges[j].Upper)) {
                continue; // To limit the number of combinations: only one of the bounds differs
              }
              var answer = extension.AreEquivalent (this.Ranges[i], this.Ranges[j]);
              Assert.That (extension.AreEquivalent (this.Ranges[j], this.Ranges[i]), Is.EqualTo (answer),
                $"step {step}: not symmetric for {this.Ranges[i]} and {this.Ranges[j]}");
              answers.Add ((step, i, j, answer, (null != results[i]) && (null != results[j])));
            }
          }
        });
      }

      Assert.That (results, Has.None.Null, "the results are not all known at the last step: incomplete scenario");
      Assert.That (results.Distinct ().Count (), Is.GreaterThan (1), "same result for all the ranges: not relevant scenario");
      Assert.Multiple (() => {
        foreach (var (step, i, j, answer, known) in answers) {
          var message = $"step {step}: {this.Ranges[i]} => {results[i]} and {this.Ranges[j]} => {results[j]}";
          if (answer == DynamicTimeEquivalence.Yes) {
            Assert.That (results[i], Is.EqualTo (results[j]), "wrong Yes at " + message);
          }
          else if (answer == DynamicTimeEquivalence.No) {
            Assert.That (results[i], Is.Not.EqualTo (results[j]), "wrong No at " + message);
          }
          else {
            Assert.That (known, Is.False, "Pending although the results are known at " + message);
          }
        }
        if (this.CheckResults) {
          for (int step = 1; step < this.Steps; ++step) {
            for (int i = 0; i < this.Ranges.Count; ++i) {
              Assert.That (stepResults[step - 1][i], Is.Null.Or.EqualTo (results[i]), $"result at step {step} for {this.Ranges[i]} changes");
            }
          }
        }
        Assert.That (answers.Any (x => (x.Answer == DynamicTimeEquivalence.Yes) && !x.Known), Is.EqualTo (this.YesBeforeResult),
          "Yes before the results are known");
      });
    }

    void RunStep (int step, Action<IDynamicTimeExtension> action)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          var extensionsProvider = new AdditionalExtensionsOnlyProvider ();
          Lemoine.Extensions.ExtensionManager.Initialize (extensionsProvider, force: true);
          foreach (var type in this.ExtensionTypes) {
            extensionsProvider.Add (type);
          }
          var machine = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindById (2);
          this.SetUp (machine, step);
          ModelDAOHelper.DAOFactory.Flush ();
          action (this.Create (machine));
        }
        finally {
          Lemoine.Extensions.ExtensionManager.ClearDeactivate ();
          Lemoine.Extensions.ExtensionManager.ClearAdditionalExtensions ();
          transaction.Rollback ();
        }
      }
    }

    /// <summary>
    /// Get the result of the dynamic time
    /// </summary>
    /// <returns>null if it is not known yet</returns>
    static string GetResult (IDynamicTimeExtension extension, UtcDateTimeRange range)
    {
      // The upper bound is inclusive, as in DynamicTime.GetDynamicTime (string, IMachine, UtcDateTimeRange)
      var limit = new UtcDateTimeRange (new LowerBound<DateTime> (null), range.Upper, false, true);
      var response = Lemoine.Business.DynamicTimes.DynamicTime
        .GetDynamicTime (extension, range.Lower.Value, new UtcDateTimeRange ("(,)"), limit);
      Assert.That (response.Timeout, Is.False, "timeout");
      if (response.NotApplicable) {
        return "NotApplicable";
      }
      else if (response.NoData) {
        return "NoData";
      }
      else {
        return response.Final?.ToString ("HH:mm:ss");
      }
    }
  }
}
