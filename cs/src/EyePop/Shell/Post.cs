using EyePop.Core;

namespace EyePop.Shell;

/// <summary>How a worker reports to the core: steps it with the input, then returns the state that step produced.</summary>
internal delegate State Post(Input input);
