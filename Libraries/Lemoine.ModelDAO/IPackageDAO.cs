// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Lemoine.Model;

namespace Lemoine.ModelDAO
{
  /// <summary>
  /// DAO interface for IPackage.
  /// </summary>
  public interface IPackageDAO: IGenericDAO<IPackage, int>
  {
    /// <summary>
    /// Find a plugin with its identifying name
    /// </summary>
    /// <param name="identifyingName"></param>
    /// <returns></returns>
    IPackage FindByIdentifyingName(string identifyingName);

    /// <summary>
    /// Find a package with its identifying name (asynchronous version)
    /// </summary>
    /// <param name="identifyingName">not null and not empty</param>
    /// <returns>null if there is no such package</returns>
    Task<IPackage> FindByIdentifyingNameAsync (string identifyingName);
  }
}
