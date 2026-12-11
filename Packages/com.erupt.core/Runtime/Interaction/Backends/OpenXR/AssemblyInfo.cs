using System.Runtime.CompilerServices;

// The Meta backend is the OpenXR backend's device-specific half: it is compiled only when the
// Meta XR Core SDK is installed, and it reads the same hand subsystem.
[assembly: InternalsVisibleTo("Erupt.Interaction.Backends.Meta")]
[assembly: InternalsVisibleTo("Erupt.Interaction.Backends.OpenXR.Tests")]
