// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Request DTO for the /WebApp/PlantStatus service
  /// </summary>
  [Api ("Request DTO for /WebApp/PlantStatus service")]
  [ApiResponse (HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route ("/WebApp/PlantStatus", "GET", Summary = "Tell if the drawing of the plant page of the web app can be published with /WebApp/PlantUpload", Notes = "")]
  public class PlantStatusRequestDTO : IReturn<PlantStatusResponseDTO>
  {
  }
}
