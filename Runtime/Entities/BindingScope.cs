using System;
using System.Collections.Generic;

namespace Emas
{
    /// <summary>Tracks reader caches for one root's initializer generation.</summary>
    internal sealed class BindingScope
    {
        private readonly List<Action<bool>> _readers = new List<Action<bool>>();
        private bool _active = true;
        private long _pass;

        /// <summary>Gets whether this initializer generation still accepts reader work.</summary>
        /// <value>False after Release; released scopes cannot be reused.</value>
        internal bool IsActive
        {
            get
            {
                return _active;
            }
        }

        /// <summary>Gets the current root read-pass identifier.</summary>
        /// <value>A value advanced before every pass over the root's traits.</value>
        internal long Pass
        {
            get
            {
                return _pass;
            }
        }

        /// <summary>Creates one active initializer generation with empty reader caches.</summary>
        internal BindingScope()
        {
        }

        /// <summary>Starts a read pass and releases every preceding cached packet.</summary>
        internal void BeginReadPass()
        {
            if (!_active)
            {
                return;
            }

            _pass++;
            foreach (Action<bool> invalidate in _readers)
            {
                invalidate(false);
            }
        }

        /// <summary>Registers a reader's internal cache and delegate cleanup.</summary>
        /// <param name="invalidate">Clears cached data; true also releases mapper delegates.</param>
        /// <exception cref="InvalidOperationException">This scope has been released.</exception>
        internal void Register(Action<bool> invalidate)
        {
            if (!_active)
            {
                throw new InvalidOperationException("This binding scope has been released.");
            }

            _readers.Add(invalidate);
        }

        /// <summary>Invalidates all readers and releases their cached packets before processing cleanup.</summary>
        internal void Release()
        {
            if (!_active)
            {
                return;
            }

            _active = false;
            _pass++;
            foreach (Action<bool> invalidate in _readers)
            {
                invalidate(true);
            }
            _readers.Clear();
        }
    }
}
