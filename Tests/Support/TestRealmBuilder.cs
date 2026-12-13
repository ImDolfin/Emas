using System;
using System.Collections.Generic;

namespace Emas.Testing
{
    /// <summary>Builds an isolated Realm for tests on Unity's main thread.</summary>
    public sealed class TestRealmBuilder
    {
        private readonly List<Action<Realm>> _configuration = new List<Action<Realm>>();
        private readonly List<Action<Realm>> _anchors = new List<Action<Realm>>();
        private ITimeSource _timeSource;

        /// <summary>Supplies the clock used for tracking and spatial processing.</summary>
        /// <param name="timeSource">The clock controlled by the test.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException">The clock is null.</exception>
        public TestRealmBuilder WithTimeSource(ITimeSource timeSource)
        {
            _timeSource = timeSource ?? throw new ArgumentNullException(nameof(timeSource));
            return this;
        }

        /// <summary>Queues Realm configuration before any configured detector starts.</summary>
        /// <param name="configure">A callback that sets up the new Realm, for example to register a blueprint or frame.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException">The callback is null.</exception>
        public TestRealmBuilder ConfigureRealm(Action<Realm> configure)
        {
            _configuration.Add(configure ?? throw new ArgumentNullException(nameof(configure)));
            return this;
        }

        /// <summary>Queues a Kind's initializer before any configured detector starts.</summary>
        /// <typeparam name="TGhost">The Ghost component type expected by the initializer.</typeparam>
        /// <param name="kind">The Kind whose Ghosts use the initializer.</param>
        /// <param name="initializer">The test initializer to register.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException">The initializer is null.</exception>
        public TestRealmBuilder AddInitializer<TGhost>(Kind kind, TestInitializer<TGhost> initializer) where TGhost : Ghost
        {
            if (initializer == null)
            {
                throw new ArgumentNullException(nameof(initializer));
            }

            return ConfigureRealm(realm => initializer.Register(realm, kind));
        }

        /// <summary>Queues an Anchor and the detectors it will start.</summary>
        /// <param name="id">The Anchor ID.</param>
        /// <param name="detectors">The detectors to attach. They must be detached when the Realm is built.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException">The detector array is null.</exception>
        public TestRealmBuilder AddAnchor(string id, params PresenceDetector[] detectors)
        {
            if (detectors == null)
            {
                throw new ArgumentNullException(nameof(detectors));
            }

            PresenceDetector[] sources = (PresenceDetector[])detectors.Clone();
            _anchors.Add(realm => realm.GetOrCreateAnchor(id, sources));
            return this;
        }

        /// <summary>Creates a Realm, applies configuration in order, and then attaches the configured detectors.</summary>
        /// <returns>The new Realm. The caller advances it with Update and owns its disposal.</returns>
        /// <remarks>If setup fails, the builder disposes the partial Realm before propagating the failure.</remarks>
        public Realm Build()
        {
            Realm realm = _timeSource == null ? new Realm() : new Realm(_timeSource);
            try
            {
                foreach (Action<Realm> configure in _configuration)
                {
                    configure(realm);
                }

                foreach (Action<Realm> addAnchor in _anchors)
                {
                    addAnchor(realm);
                }

                return realm;
            }
            catch
            {
                realm.Dispose();
                throw;
            }
        }
    }
}
