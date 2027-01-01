// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Lemoine.Extensions.Web.Attributes;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Response DTO for the /WebApp/PlantUpload service
  /// </summary>
  [Api ("PlantUpload Response DTO")]
  public class PlantUploadResponseDTO
  {
    /// <summary>
    /// File name of the copy of the previous drawing, in the directory images of the web app.
    /// null if there was no previous drawing
    /// </summary>
    public string Backup { get; set; }
  }
}
