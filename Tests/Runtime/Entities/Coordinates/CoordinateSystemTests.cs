using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies invalid source axes cannot replace a usable coordinate convention.
    /// </summary>
    public sealed class CoordinateSystemTests
    {
        /// <summary>
        /// A rejected coordinate edit leaves the existing projection usable.
        /// </summary>
        [Test]
        public void InvalidCoordinates_LeaveFrameConfigurationUsable()
        {
            // Arrange. Begin with a frame whose mapping we can verify after the rejected edit.
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = default,
                Coordinates = CoordinateSystem.NorthEastDown
            };

            // Act. Attempt the invalid edit and project through the remaining mapping.
            try
            {
                frame.Coordinates = default;
            }
            catch (ArgumentException)
            {
                // Project through the mapping that preceded the edit.
            }

            ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(2, 3, 5), out Vector3 position);

            // Assert
            Assert.That(position, Is.EqualTo(new Vector3(3, -5, 2)));
        }

        /// <summary>A frame rejects a default coordinate convention.</summary>
        [Test]
        public void Coordinates_RejectsDefaultConvention()
        {
            ReferenceFrame frame = new ReferenceFrame();

            Assert.Throws<ArgumentException>(() => frame.Coordinates = default);
        }

        /// <summary>A custom coordinate system requires three different valid axes.</summary>
        /// <param name="right">The proposed source axis mapped to Unity's right axis.</param>
        [TestCase(Axis.NegativeY)]
        [TestCase((Axis)42)]
        public void Constructor_RejectsRepeatedOrUnknownAxes(Axis right)
        {
            // Arrange. Use one fixed up and forward pair to exercise invalid right axes.
            Axis up = Axis.PositiveY;
            Axis forward = Axis.PositiveZ;

            // Act and assert
            Assert.Throws<ArgumentException>(() => new CoordinateSystem(right, up, forward));
        }
    }
}
