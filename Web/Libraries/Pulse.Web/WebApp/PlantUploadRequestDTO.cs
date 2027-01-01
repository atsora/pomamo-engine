// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Request DTO for the /WebApp/PlantUpload service
  ///
  /// The drawing (SVG) is the raw body of the POST request
  /// </summary>
  [Api ("Request DTO for /WebApp/PlantUpload service")]
  [ApiResponse (HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route ("/WebApp/PlantUpload", "POST", Summary = "Replace the drawing of the plant page of the web app (images/plant.svg), the SVG being the raw request body", Notes = "The content type of the request must be image/svg+xml. A drawing with a script or an external content is refused. The previous drawing is kept next to the new one")]
  public class PlantUploadRequestDTO : IReturn<PlantUploadResponseDTO>
  {
  }
}
