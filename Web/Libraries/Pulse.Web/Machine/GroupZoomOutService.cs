// Copyright (C) 2009-2023 Lemoine Automation Technologies
// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Lemoine.Core.Cache;
using Lemoine.Core.Log;
using Pulse.Web.CommonResponseDTO;
using Lemoine.Extensions.Web.Responses;
using Lemoine.Web;
using Lemoine.Business.Machine;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.WebMiddleware.HttpContext;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace Pulse.Web.Machine
{
  /// <summary>
  /// Description of XxxService
  /// </summary>
  public class GroupZoomOutService
    : GenericCachedService<GroupZoomOutRequestDTO>
    , IHttpContextSupport
    , IUserSpecificResponseSupport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (GroupZoomOutService).FullName);

    /// <summary>
    /// <see cref="IHttpContextSupport"/>
    /// </summary>
    public HttpContext HttpContext { get; set; }

    /// <summary>
    /// <see cref="IUserSpecificResponseSupport"/>
    /// </summary>
    public ClaimsPrincipal SpecificUser { get; set; }

    #region Constructors
    /// <summary>
    /// 
    /// </summary>
    public GroupZoomOutService ()
      : base (Lemoine.Core.Cache.CacheTimeOut.CurrentShort)
    {
    }
    #endregion // Constructors

    /// <summary>
    /// Response to GET request (no cache)
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public override object GetWithoutCache (GroupZoomOutRequestDTO request)
    {
      if (null == request.GroupId) {
        if (log.IsErrorEnabled) {
          log.Error ("GetWithoutCache: requested group id is null");
        }
        return new ErrorDTO ("No group id is defined", ErrorStatus.WrongRequestParameter);
      }

      var authorizedMachines = Lemoine.Business.ServiceProvider
        .Get (new Lemoine.Business.Machine.AuthorizedMachines (this.HttpContext?.User));
      if (authorizedMachines.UserSpecific) {
        this.SpecificUser = this.HttpContext?.User;
      }
      if (!authorizedMachines.IsGroupAuthorized (request.GroupId)) {
        log.Warn ($"GetWithoutCache: group with id {request.GroupId} is not authorized");
        return new GroupZoomOutResponseDTO (); // Same response as for a group without any zoom
      }

      var businessRequest = new Lemoine.Business.Machine.GroupZoomOut (request.GroupId);
      var businessResponse = Lemoine.Business.ServiceProvider
        .Get (businessRequest);
      if (null == businessResponse) {
        log.Fatal ("GetWithoutCache: unexpected null business response");
        return new ErrorDTO ("Unexpected null response", ErrorStatus.UnexpectedError);
      }
      var responseDto = new GroupZoomOutResponseDTO ();
      if (!string.IsNullOrEmpty (businessResponse.Parent) && !authorizedMachines.IsGroupAuthorized (businessResponse.Parent)) {
        log.Warn ($"GetWithoutCache: parent {businessResponse.Parent} of {request.GroupId} is not authorized");
        return responseDto;
      }
      responseDto.Dynamic = businessResponse.Dynamic;
      responseDto.Parent = businessResponse.Parent;
      if (log.IsDebugEnabled) {
        log.Debug ($"GetWithoutCache: parent of {request.GroupId}: {responseDto.Parent}");
      }
      return responseDto;
    }
  }
}
