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
using System.ComponentModel;
using Lemoine.Web.User;

namespace Pulse.Web.User
{
  /// <summary>
  /// Request DTO
  /// </summary>
  [Api ("Request DTO for /User/ValidateAuthenticationCode service")]
  [ApiResponse (HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route ("/User/ValidateAuthenticationCode/", "POST", Summary = "Log in a user from the authorization code of an external identity provider (OAuth2)", Notes = "Second step of the OAuth2 authorization code flow: the web service exchanges the code for a token with the identity provider, and returns the permissions and the tokens of the matching user")]
  [AllowAnonymous]
  public class ValidateAuthenticationCodeRequestDTO : IReturn<UserPermissionsResponseDTO>
  {
  }

  /// <summary>
  /// Post DTO
  /// </summary>
  public class ValidateAuthenticationCodePostDTO
  {
    /// <summary>
    /// Kind of authentication to use: name of the authentication plugin, for example FordAdfs
    /// </summary>
    public string AuthenticationKind { get; set; }

    /// <summary>
    /// [Optional] Authentication name in case there are several configurations with the same kind of authentication
    /// </summary>
    [DefaultValue("")]
    public string AuthenticationName { get; set; } = "";

    /// <summary>
    /// Authorization code that the identity provider returned to the web application after the login of the user (OAuth2 authorization code, not a JWT)
    /// </summary>
    public string Code { get; set; }

    /// <summary>
    /// OAuth2 state that was returned with the code, if the identity provider requires it
    /// </summary>
    [DefaultValue ("")]
    public string State { get; set; } = "";
  }
}
