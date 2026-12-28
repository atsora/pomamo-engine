// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Net;

#if NSERVICEKIT
using NServiceKit.ServiceHost;
#else // !NSERVICEKIT
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;
#endif // NSERVICEKIT
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Responses;
using Lemoine.Web.User;

namespace Pulse.Web.User
{
  /// <summary>
  /// Request DTO
  /// </summary>
  [Api ("Request DTO for /User/RenewToken service")]
  [ApiResponse (HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route ("/User/RenewToken/", "POST", Summary = "Renew the access token of a user from a refresh token", Notes = "The refresh token is revoked and a new one is returned with the new access token")]
  [AllowAnonymous]
  public class RenewTokenRequestDTO : IReturn<UserPermissionsResponseDTO>
  {
  }

  /// <summary>
  /// POST Dto for /User/RenewToken
  /// </summary>
  public class RenewTokenPostDto
  {
    /// <summary>
    /// Login of the user the refresh token belongs to (required)
    /// </summary>
    public string Login { get; set; } = "";

    /// <summary>
    /// Refresh token previously returned by /User/Permissions, /User/ValidateAuthenticationCode or /User/RenewToken
    /// </summary>
    public string RefreshToken { get; set; }
  }
}
