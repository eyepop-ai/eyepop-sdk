// Package eyepop is the EyePop Go SDK. It reports its version only.
package eyepop

import "runtime/debug"

const modulePath = "github.com/eyepop-ai/eyepop-sdk/go/v4"

// Version returns the module version, or "(devel)" when built locally.
func Version() string {
	if bi, ok := debug.ReadBuildInfo(); ok {
		for _, d := range bi.Deps {
			if d.Path == modulePath {
				return d.Version
			}
		}
	}
	return "(devel)"
}
