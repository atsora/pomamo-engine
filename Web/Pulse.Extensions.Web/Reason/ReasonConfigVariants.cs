// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Extensions.Web.Reason
{
  /// <summary>
  /// The rules the variants of a reason follow
  ///
  /// <item>a variant carries exactly one main option (<see cref="IReasonConfigAvailableOption.Displayable"/>);</item>
  /// <item>the names the variants of a reason are offered under differ, ignoring the case and
  /// the surrounding spaces: at most one variant falls back to the name of the reason.</item>
  /// </summary>
  public static class ReasonConfigVariants
  {
    /// <summary>
    /// The name the operator is offered a reason under through one of its variants
    /// </summary>
    /// <param name="reasonName">nullable</param>
    /// <param name="variant">nullable: no variant</param>
    /// <returns>the display of the variant when it is set, else the name of the reason</returns>
    public static string GetDisplay (string reasonName, IReasonConfigVariant variant)
      => string.IsNullOrWhiteSpace (variant?.Display) ? reasonName : variant.Display;

    /// <summary>
    /// The rules the variants of a reason break
    /// </summary>
    /// <param name="availableOptions">not null, the options every extension declares</param>
    /// <param name="reasonName">nullable, the name of the reason</param>
    /// <param name="variants">nullable, the variants of the reason</param>
    /// <returns>not null, empty when the variants are valid</returns>
    public static IList<string> Check (IEnumerable<IReasonConfigAvailableOption> availableOptions, string reasonName, IEnumerable<IReasonConfigVariant> variants)
    {
      if (availableOptions is null) {
        throw new ArgumentNullException (nameof (availableOptions));
      }
      var errors = new List<string> ();
      var variantList = variants?.ToList () ?? new List<IReasonConfigVariant> ();
      var mainOptionNames = new HashSet<string> (availableOptions.Where (x => x.Displayable).Select (x => x.Name), StringComparer.Ordinal);

      if (variantList.Any (x => 1 != x.Options.Count (y => mainOptionNames.Contains (y.Name)))) {
        errors.Add ($"A variant of a reason requires exactly one of the options {string.Join (", ", mainOptionNames)}");
      }

      var duplicates = variantList
        .Select (x => GetDisplay (reasonName, x))
        .GroupBy (x => x?.Trim () ?? "", StringComparer.CurrentCultureIgnoreCase)
        .Where (x => 1 < x.Count ())
        .Select (x => x.Key)
        .ToList ();
      if (duplicates.Any ()) {
        errors.Add ($"Several variants of the reason are displayed as {string.Join (", ", duplicates.Select (x => $"\"{x}\""))}: their display names must differ");
      }

      return errors;
    }
  }
}
