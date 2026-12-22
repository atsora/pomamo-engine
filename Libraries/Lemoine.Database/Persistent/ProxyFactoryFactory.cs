// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Reflection;
using NHibernate.Bytecode;
using NHibernate.Proxy;

namespace Lemoine.Database.Persistent
{
  /// <summary>
  /// Proxy factory factory of NHibernate (property proxyfactory.factory_class): the default one of NHibernate
  /// (<see cref="StaticProxyFactoryFactory"/>), with a proxy validator that ignores the methods of <see cref="object"/>
  ///
  /// Since .NET 10, <see cref="object.MemberwiseClone"/> is protected internal (protected before), and the proxy
  /// validator of NHibernate 5.4 rejects it as a non-virtual method that a proxy can't override
  /// (InvalidProxyTypeException "method MemberwiseClone should be 'public/protected virtual'")
  /// </summary>
  public sealed class ProxyFactoryFactory : IProxyFactoryFactory
  {
    readonly StaticProxyFactoryFactory m_proxyFactoryFactory = new StaticProxyFactoryFactory ();

    /// <summary>
    /// <see cref="IProxyFactoryFactory"/>
    ///
    /// A new instance each time, like in <see cref="StaticProxyFactoryFactory"/>: the validator keeps the errors
    /// of the validated type in a field, it is not thread-safe
    /// </summary>
    public IProxyValidator ProxyValidator => new ProxyTypeValidator ();

    /// <summary>
    /// <see cref="IProxyFactoryFactory"/>
    /// </summary>
    public IProxyFactory BuildProxyFactory () => m_proxyFactoryFactory.BuildProxyFactory ();

    /// <summary>
    /// <see cref="IProxyFactoryFactory"/>
    /// </summary>
    public bool IsInstrumented (Type entityClass) => m_proxyFactoryFactory.IsInstrumented (entityClass);

    /// <summary>
    /// <see cref="IProxyFactoryFactory"/>
    /// </summary>
    public bool IsProxy (object entity) => m_proxyFactoryFactory.IsProxy (entity);

    /// <summary>
    /// Proxy validator of NHibernate that does not check the methods of <see cref="object"/>,
    /// which the persistent classes can't change
    /// </summary>
    sealed class ProxyTypeValidator : DynProxyTypeValidator
    {
      protected override void CheckMethodIsVirtual (Type type, MethodInfo method)
      {
        if (method.DeclaringType == typeof (object)) {
          return;
        }
        base.CheckMethodIsVirtual (type, method);
      }
    }
  }
}
