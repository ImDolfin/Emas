using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Loads the Relative World sample and restores scene time after each scenario.
    /// </summary>
    public abstract class RelativeWorldTestFixture
    {
        /// <summary>Identifies the cars published by the sample source.</summary>
        protected static readonly Kind CarKind = new Kind("relative.car");

        private Scene _scene;

        private float _timeScale;

        /// <summary>
        /// Pauses scaled scene time while each scenario chooses automatic or manual SDK advancement.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _timeScale = Time.timeScale;
            Time.timeScale = 0f;
        }

        /// <summary>
        /// Unloads the sample and its owned realm after the scenario.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish releasing the scenario assets.</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(_scene);
            }

            Time.timeScale = _timeScale;
        }

        /// <summary>Loads and restarts the authored sample scene.</summary>
        /// <param name="withImpairments">Whether to retain authored packet delay, noise and speed.</param>
        /// <param name="automaticAdvance">Whether the source clock advances automatically.</param>
        /// <returns>An iterator that waits for the scene and road baseline.</returns>
        protected IEnumerator Load(bool withImpairments = false, bool automaticAdvance = false)
        {
            const string path = "Assets/Samples/RelativeWorld/RelativeWorld.unity";
            yield return SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
            _scene = SceneManager.GetSceneByPath(path);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            source.AutomaticAdvance = automaticAdvance;
            if (!withImpairments)
            {
                source.SpeedKilometersPerHour = 28.8f;
                source.SimulateJitterAndDelay = false;
            }

            // Loading may take time before this coroutine resumes. Restart tracking so manual
            // tests start at SDK time zero and RoadMotion starts from the new reference frame.
            RealmSetup setup = Find<RealmSetup>();
            setup.gameObject.SetActive(false);
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            if (!withImpairments)
            {
                // Disable filters before RoadMotion reads this frame. Even a small prediction lead could
                // otherwise be counted as travel when these tests switch to raw poses.
                UseDirectPresentation(setup.Realm);
            }
            yield return null;
            yield return null; // Let RoadMotion capture the initial reference before manually advancing the SDK.
        }

        /// <summary>Selects raw poses for exact mapping assertions.</summary>
        /// <param name="realm">The Realm under test.</param>
        protected static void UseDirectPresentation(Realm realm)
        {
            // These mapping tests advance SDK time in jumps, independently of the display clock.
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(null);
            foreach (IGhost entity in realm.Ghosts)
            {
                Ghost ghost = (Ghost)entity;
                ghost.GetRequired<Extrapolation>().enabled = false;
                ghost.GetRequired<Smoothing>().enabled = false;
                // Exact mapping setup deliberately bypasses live-tuning transitions.
                ghost.GetRequired<Spatial>().ResetPresentation();
            }
            realm.Update();
        }

        /// <summary>Finds a component in the loaded sample.</summary>
        /// <typeparam name="T">The required component type.</typeparam>
        /// <returns>The first matching component.</returns>
        protected T Find<T>() where T : Component
        {
            foreach (GameObject root in _scene.GetRootGameObjects())
            {
                T component = root.GetComponentInChildren<T>();
                if (component != null)
                {
                    return component;
                }
            }
            throw new InvalidOperationException("Missing authored sample component: " + typeof(T).Name);
        }

        /// <summary>Finds a sample car by identifier.</summary>
        /// <param name="realm">The Realm under test.</param>
        /// <param name="id">The car identifier.</param>
        /// <returns>The published Ghost.</returns>
        protected static Ghost Car(Realm realm, string id)
        {
            if (!realm.TryGetGhost(new Key("relative-world", CarKind, id), out IGhost ghost))
            {
                throw new InvalidOperationException("Missing published car: " + id);
            }
            return (Ghost)ghost;
        }

        /// <summary>Finds a bird foot by identifier.</summary>
        /// <param name="realm">The Realm under test.</param>
        /// <param name="id">The foot identifier.</param>
        /// <returns>The published Ghost.</returns>
        protected static Ghost Foot(Realm realm, string id)
        {
            Key key = new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdFootKind, id);
            if (!realm.TryGetGhost(key, out IGhost ghost))
            {
                throw new InvalidOperationException("Missing published foot: " + id);
            }
            return (Ghost)ghost;
        }

        /// <summary>Checks that both feet share the bird's frame and keep their authored offsets.</summary>
        /// <param name="bird">The attachment parent.</param>
        /// <param name="left">The left foot.</param>
        /// <param name="right">The right foot.</param>
        protected static void AssertFeetAttached(Ghost bird, Ghost left, Ghost right)
        {
            Ghost[] feet = { left, right };
            for (int index = 0; index < feet.Length; index++)
            {
                Ghost foot = feet[index];
                Assert.That(foot.GetComponent<Spatial>().AttachedTo, Is.EqualTo(bird.Key));
                Vector3 offset = Quaternion.Inverse(
                    bird.transform.rotation) * (foot.transform.position - bird.transform.position);
                Assert.That(Vector3.Distance(offset, new Vector3(index == 0 ? -0.085f : 0.085f, -0.09f, 0.02f)),
                    Is.LessThan(0.0001f));
                Assert.That(Quaternion.Angle(foot.transform.rotation, bird.transform.rotation), Is.LessThan(0.01f));
                Assert.That(foot.transform.parent, Is.SameAs(bird.transform.parent));
            }
        }

        /// <summary>Checks that a followed Ghost stays at the Unity origin.</summary>
        /// <param name="origin">The Ghost followed by the frame.</param>
        protected static void AssertOriginPose(Ghost origin)
        {
            Assert.That(origin.transform.position.sqrMagnitude, Is.LessThan(0.000001f));
            Assert.That(Quaternion.Angle(origin.transform.rotation, Quaternion.identity), Is.LessThan(0.01f));
        }

        /// <summary>Gets the projection context of the sample frame.</summary>
        /// <param name="realm">The Realm under test.</param>
        /// <returns>The available projection context.</returns>
        protected static ProjectionContext FrameContext(Realm realm)
        {
            if (!SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out ProjectionContext context))
            {
                throw new InvalidOperationException("The authored reference has no projection context.");
            }
            return context;
        }

        /// <summary>Builds the mapping from source positions into Unity.</summary>
        /// <param name="realm">The Realm under test.</param>
        /// <returns>The current local projection.</returns>
        protected static LocalProjection FrameProjection(Realm realm)
        {
            ProjectionContext context = FrameContext(realm);
            ReferenceFrame frame = realm.ReferenceFrame;
            return new LocalProjection(context.Local.HasPosition, context.Source.Position, frame.UnityPosition,
                context.Local.ToUnityRotation(Quaternion.identity), context.Source.Context.Coordinates,
                frame.MaxDistance, frame.Space);
        }

        /// <summary>Waits up to 120 frames for a newer spatial observation.</summary>
        /// <param name="spatial">The visible spatial state.</param>
        /// <param name="previous">The last observed timestamp.</param>
        /// <returns>An iterator that checks the observation advances.</returns>
        protected static IEnumerator WaitForSampleAfter(Spatial spatial, Timestamp previous)
        {
            int frame = 0;
            while ((!spatial.PositionTime.HasValue
                || spatial.PositionTime.Value.CompareTo(previous) <= 0) && frame < 120)
            {
                frame++;
                yield return null;
            }

            if (!spatial.PositionTime.HasValue || spatial.PositionTime.Value.CompareTo(previous) <= 0)
            {
                throw new TimeoutException("The spatial result did not advance beyond the previous sample.");
            }
        }

        /// <summary>Waits up to 120 frames for a stopped source timestamp to settle.</summary>
        /// <param name="spatial">The visible spatial state.</param>
        /// <returns>An iterator that checks the timestamp holds for three frames.</returns>
        protected static IEnumerator WaitForStableSample(Spatial spatial)
        {
            Timestamp? previous = spatial.PositionTime;
            int stableFrames = 0;
            for (int frame = 0; frame < 120 && stableFrames < 3; frame++)
            {
                yield return null;
                Timestamp? current = spatial.PositionTime;
                if (previous.HasValue && current.HasValue && current.Value.Equals(previous.Value))
                {
                    stableFrames++;
                }
                else
                {
                    stableFrames = 0;
                }

                previous = current;
            }

            if (stableFrames != 3)
            {
                throw new TimeoutException("The stopped SDK sample did not remain stable for three frames.");
            }
        }
    }
}
