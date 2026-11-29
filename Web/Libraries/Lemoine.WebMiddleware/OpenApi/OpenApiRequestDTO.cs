// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Lemoine.Extensions.Web.Attributes;

namespace Lemoine.WebMiddleware.OpenApi
{
  /// <summary>
  /// Request DTO of the OpenAPI document of the REST services
  /// </summary>
  [Api ("OpenAPI 3.1 document of the REST services of the web service, plugins included, generated from their request DTOs")]
  [ApiResponse (HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route ("/OpenApi", "GET", Summary = "OpenAPI 3.1 document of the REST services", Notes = "To use with ?Domain=&Format=")]
  [Route ("/OpenApi/{Domain}", "GET", Summary = "OpenAPI 3.1 document of the REST services of a domain", Notes = "To use with ?Format=")]
  public class OpenApiRequestDTO
  {
    /// <summary>
    /// Only the routes of this domain, the first segment of their path (case-insensitive), for example Reason
    /// </summary>
    [ApiMember (Name = "Domain", Description = "Only the routes of this domain, the first segment of their path (case-insensitive), for example Reason. Default: all", ParameterType = "path", DataType = "string", IsRequired = false)]
    public string? Domain { get; set; }

    /// <summary>
    /// yaml (default) or json
    /// </summary>
    [ApiMember (Name = "Format", Description = "yaml (default) or json", ParameterType = "query", DataType = "string", IsRequired = false)]
    public string? Format { get; set; }
  }
}
