using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Captures one Kind's root construction, declared contracts and source-binding callback.</summary>
    internal sealed class KindDefinition
    {
        /// <summary>Identifies the Kind whose future roots use this definition.</summary>
        internal readonly Kind Kind;

        /// <summary>Identifies the authoring asset, or null for a code-only definition.</summary>
        internal readonly ManifestationBlueprint Asset;

        /// <summary>References the application-owned root prefab, or null for generated roots.</summary>
        internal readonly Ghost GhostPrefab;

        /// <summary>Identifies the minimum Ghost component type required by this definition.</summary>
        internal readonly Type RootType;

        private readonly Action<Presence, Ghost> _initialize;
        private readonly Type[] _requiredContracts;

        /// <summary>Captures and validates root authoring before it can create tracked entities.</summary>
        /// <param name="kind">The valid Kind configured by this definition.</param>
        /// <param name="asset">The optional application-owned authoring asset.</param>
        /// <param name="ghostPrefab">The optional authored root.</param>
        /// <param name="rootType">The required Ghost type.</param>
        /// <param name="initialize">The optional captured binding callback.</param>
        /// <param name="requiredContracts">
        /// Root interfaces or MonoBehaviour types; null declares no additional contracts.
        /// </param>
        /// <exception cref="ArgumentException">The Kind, component type or declared root composition is invalid.</exception>
        internal KindDefinition(Kind kind, ManifestationBlueprint asset, Ghost ghostPrefab, Type rootType,
            Action<Presence, Ghost> initialize, IEnumerable<Type> requiredContracts)
        {
            if (!kind.IsValid)
            {
                throw new ArgumentException("A Kind definition requires a valid Kind.", nameof(kind));
            }
            if (rootType == null || !typeof(Ghost).IsAssignableFrom(rootType)
                || rootType.ContainsGenericParameters || rootType.IsGenericType)
            {
                throw new ArgumentException("The root type must be a non-generic Ghost component type.", nameof(rootType));
            }
            if (!ReferenceEquals(ghostPrefab, null) && ghostPrefab == null)
            {
                throw new ArgumentException("The root prefab was destroyed.", nameof(ghostPrefab));
            }
            if (ghostPrefab == null && rootType.IsAbstract)
            {
                throw new ArgumentException("An abstract Ghost type requires a compatible root prefab.", nameof(rootType));
            }

            Kind = kind;
            Asset = asset;
            GhostPrefab = ghostPrefab;
            RootType = rootType;
            _initialize = initialize;
            _requiredContracts = CopyContracts(requiredContracts);
            string error = ghostPrefab == null
                ? FindDeclarationError(DeclaredComponents(rootType))
                : FindRootError(ghostPrefab.gameObject);
            if (error != null)
            {
                throw new ArgumentException("Kind '" + kind.Id + "': " + error, nameof(ghostPrefab));
            }
        }

        /// <summary>Captures new authoring references while preserving the separately registered binding plan.</summary>
        /// <param name="asset">The new authoring asset, or null when removing its prefab mapping.</param>
        /// <param name="ghostPrefab">The new root prefab, or null for generated roots.</param>
        /// <returns>A validated replacement for future root construction.</returns>
        /// <exception cref="ArgumentException">The new prefab cannot satisfy the captured type or contracts.</exception>
        internal KindDefinition WithPrefab(ManifestationBlueprint asset, Ghost ghostPrefab)
        {
            return new KindDefinition(Kind, asset, ghostPrefab, RootType, _initialize, _requiredContracts);
        }

        /// <summary>Captures a typed binding callback for future roots without changing retained definitions.</summary>
        /// <typeparam name="TGhost">The Ghost component required by the callback.</typeparam>
        /// <param name="initialize">The new binding callback.</param>
        /// <returns>A validated definition with the new root type and callback.</returns>
        /// <exception cref="ArgumentNullException">The initializer is null.</exception>
        /// <exception cref="ArgumentException">The current prefab or declarations cannot satisfy the new root type.</exception>
        internal KindDefinition WithInitializer<TGhost>(Action<Presence, TGhost> initialize) where TGhost : Ghost
        {
            if (initialize == null)
            {
                throw new ArgumentNullException(nameof(initialize));
            }

            return new KindDefinition(Kind, Asset, GhostPrefab, typeof(TGhost),
                (presence, root) => initialize(presence, (TGhost)root), _requiredContracts);
        }

        /// <summary>Freezes an Anchor override and its requirements for one created root.</summary>
        /// <param name="initialize">The Anchor binding callback, or null to retain the Kind callback.</param>
        /// <param name="requiredContracts">Additional requirements declared by the Anchor initializer.</param>
        /// <returns>A validated definition with the effective binding callback.</returns>
        /// <exception cref="ArgumentException">The root cannot provide the combined declared contracts.</exception>
        internal KindDefinition WithOverride(Action<Presence, Ghost> initialize, IEnumerable<Type> requiredContracts)
        {
            List<Type> combined = new List<Type>(_requiredContracts);
            combined.AddRange(CopyContracts(requiredContracts));
            return new KindDefinition(Kind, Asset, GhostPrefab, RootType, initialize ?? _initialize, combined);
        }

        /// <summary>Resolves the concrete type used when a caller requests a more specific generated root.</summary>
        /// <param name="requestedType">The Ghost type requested through preparation or direct publication.</param>
        /// <returns>The most specific compatible root type.</returns>
        /// <exception cref="InvalidOperationException">The requested type is incompatible or cannot be constructed.</exception>
        internal Type ResolveRootType(Type requestedType)
        {
            Type result;
            if (requestedType.IsAssignableFrom(RootType))
            {
                result = RootType;
            }
            else if (RootType.IsAssignableFrom(requestedType))
            {
                result = requestedType;
            }
            else
            {
                throw new InvalidOperationException("Kind '" + Kind.Id + "' requires " + RootType.FullName
                    + "; it cannot provide " + requestedType.FullName + ".");
            }

            if (GhostPrefab == null && (result.IsAbstract || result.ContainsGenericParameters || result.IsGenericType))
            {
                throw new InvalidOperationException("Kind '" + Kind.Id + "' cannot construct " + result.FullName + ".");
            }
            return result;
        }

        /// <summary>Captures a caller's compatible concrete root type before validating Anchor requirements.</summary>
        /// <param name="requestedType">The Ghost type selected by preparation or direct publication.</param>
        /// <returns>This definition or a more specific validated definition for the new root.</returns>
        /// <exception cref="InvalidOperationException">The requested type is incompatible or cannot be constructed.</exception>
        /// <exception cref="ArgumentException">The authored prefab cannot provide the requested type.</exception>
        internal KindDefinition ForRootType(Type requestedType)
        {
            Type rootType = ResolveRootType(requestedType);
            return rootType == RootType ? this
                : new KindDefinition(Kind, Asset, GhostPrefab, rootType, _initialize, _requiredContracts);
        }

        /// <summary>Checks the live root and invokes its captured callback inside tracking's failure boundary.</summary>
        /// <param name="presence">The handle whose weak source is ready for binding.</param>
        /// <param name="root">The retained root whose components must still satisfy the definition.</param>
        /// <exception cref="InvalidOperationException">A required live root component is missing or ambiguous.</exception>
        internal void Initialize(Presence presence, Ghost root)
        {
            string error = root == null ? "the Ghost root was destroyed." : FindRootError(root.gameObject);
            if (error != null)
            {
                throw new InvalidOperationException("Kind '" + Kind.Id + "': " + error);
            }
            _initialize?.Invoke(presence, root);
        }

        private string FindRootError(GameObject root)
        {
            List<Type> components = new List<Type>();
            foreach (MonoBehaviour component in root.GetComponents<MonoBehaviour>())
            {
                if (component != null)
                {
                    components.Add(component.GetType());
                }
            }
            return FindDeclarationError(components);
        }

        private string FindDeclarationError(IReadOnlyList<Type> components)
        {
            string error = FindContractError(RootType, components);
            if (error != null)
            {
                return error;
            }
            foreach (Type contract in _requiredContracts)
            {
                error = FindContractError(contract, components);
                if (error != null)
                {
                    return error;
                }
            }
            return null;
        }

        private static string FindContractError(Type contract, IReadOnlyList<Type> components)
        {
            int count = 0;
            foreach (Type component in components)
            {
                if (contract.IsAssignableFrom(component))
                {
                    count++;
                }
            }
            return count == 1 ? null : "required root contract " + contract.FullName + " has " + count
                + " matching MonoBehaviours; exactly one is required.";
        }

        private static Type[] CopyContracts(IEnumerable<Type> contracts)
        {
            List<Type> result = new List<Type>();
            if (contracts != null)
            {
                foreach (Type contract in contracts)
                {
                    if (contract == null || contract.ContainsGenericParameters
                        || (!contract.IsInterface && !typeof(MonoBehaviour).IsAssignableFrom(contract)))
                    {
                        throw new ArgumentException(
                            "Required contracts must be closed interfaces or MonoBehaviour types.", nameof(contracts));
                    }
                    if (!result.Contains(contract))
                    {
                        result.Add(contract);
                    }
                }
            }
            return result.ToArray();
        }

        private static IReadOnlyList<Type> DeclaredComponents(Type rootType)
        {
            List<Type> result = new List<Type>();
            HashSet<Type> visited = new HashSet<Type>();
            AddDeclaredComponent(rootType, result, visited);
            return result;
        }

        private static void AddDeclaredComponent(Type type, List<Type> components, HashSet<Type> visited)
        {
            if (type == null || !visited.Add(type))
            {
                return;
            }
            if (!typeof(Component).IsAssignableFrom(type))
            {
                throw new ArgumentException("RequireComponent must declare a Component type: " + type.FullName + ".");
            }

            // A required base component is already supplied by an earlier derived component, including the Ghost itself.
            bool supplied = false;
            foreach (Type existing in components)
            {
                supplied |= type.IsAssignableFrom(existing);
            }
            if (!supplied && (type.IsGenericType || type.ContainsGenericParameters || type.IsAbstract))
            {
                throw new ArgumentException("RequireComponent declares an unconstructable component: " + type.FullName + ".");
            }
            if (!supplied && typeof(MonoBehaviour).IsAssignableFrom(type))
            {
                components.Add(type);
            }

            foreach (RequireComponent requirement in type.GetCustomAttributes(typeof(RequireComponent), true))
            {
                AddDeclaredComponent(requirement.m_Type0, components, visited);
                AddDeclaredComponent(requirement.m_Type1, components, visited);
                AddDeclaredComponent(requirement.m_Type2, components, visited);
            }
        }
    }
}
