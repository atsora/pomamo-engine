// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Lemoine.Extensions.Web.Attributes;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Response DTO for the /WebApp/PlantStatus service
  /// </summary>
  [Api ("PlantStatus Response DTO")]
  public class PlantStatusResponseDTO
  {
    /// <summary>
    /// Is the web app installed on the computer of the web service, so that its drawing can be published?
    /// </summary>
    public bool Available { get; set; }

    /// <summary>
    /// Is there already a drawing?
    /// </summary>
    public bool Exists { get; set; }
  }
}
