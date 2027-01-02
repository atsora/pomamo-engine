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
  public class GroupZoomInService
    : GenericCachedService<GroupZoomInRequestDTO>
    , IHttpContextSupport
    , IUserSpecificResponseSupport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (GroupZoomInService).FullName);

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
    public GroupZoomInService ()
      : base (Lemoine.Core.Cache.CacheTimeOut.CurrentShort)
    {
    }
    #endregion // Constructors

    /// <summary>
    /// Response to GET request (no cache)
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public override object GetWithoutCache (GroupZoomInRequestDTO request)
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
        // Same response as for a group without any zoom
        return new GroupZoomInResponseDTO { Children = new List<string> (), ChildrenDetails = request.Details ? new List<GroupDTO> () : null };
      }

      var businessRequest = new Lemoine.Business.Machine.GroupZoomIn (request.GroupId);
      var businessResponse = Lemoine.Business.ServiceProvider
        .Get (businessRequest);
      if (null == businessResponse) {
        log.Fatal ("GetWithoutCache: unexpected null business response");
        return new ErrorDTO ("Unexpected null response", ErrorStatus.UnexpectedError);
      }
      var responseDto = new GroupZoomInResponseDTO ();
      responseDto.Dynamic = businessResponse.Dynamic;
      responseDto.Children = businessResponse.Children
        .Where (groupId => authorizedMachines.IsGroupAuthorized (groupId))
        .ToList ();
      if (log.IsDebugEnabled) {
        log.Debug ($"GetWithoutCache: children of {request.GroupId}: {string.Join (",", responseDto.Children)}");
      }
      if (request.Details) {
        responseDto.ChildrenDetails = responseDto.Children
          .Select (groupId => GetGroupDetails (groupId))
          .Where (d => null != d)
          .ToList ();
      }
      return responseDto;
    }

    GroupDTO GetGroupDetails (string groupId)
    {
      var groupRequest = new Lemoine.Business.Machine.GroupFromId (groupId);
      var group = Lemoine.Business.ServiceProvider
        .Get (groupRequest);
      if (null == group) {
        if (log.IsErrorEnabled) {
          log.Error ($"GetGroupDetails: unknown group with id {groupId}");
        }
        return null;
      }
      return new GroupDTO (group);
    }
  }
}
