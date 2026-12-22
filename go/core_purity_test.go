package eyepop

import (
	"fmt"
	"go/ast"
	"go/parser"
	"go/token"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"testing"
)

// What the core may import. The members of a package are listed when only some of them are pure.
var pureImports = map[string][]string{
	"encoding/binary": nil,
	"encoding/json":   nil,
	"errors":          nil,
	"fmt":             {"Errorf", "Sprintf"},
	"io":              {"EOF", "ReadCloser"},
	"math":            nil,
	"net/netip":       nil,
	"net/url":         nil,
	"regexp":          nil,
	"slices":          nil,
	"strconv":         nil,
	"strings":         nil,
	"time":            {"Duration", "Time", "Parse", "Second", "Minute"},
}

func TestTheCoreHasNoIOClockRandomnessOrGoroutine(t *testing.T) {
	paths, err := filepath.Glob("core_*.go")
	if err != nil {
		t.Fatal(err)
	}
	paths = slices.DeleteFunc(paths, func(path string) bool { return strings.HasSuffix(path, "_test.go") })
	if len(paths) == 0 {
		t.Fatal("found no file of the core")
	}
	for _, path := range paths {
		file, err := parser.ParseFile(token.NewFileSet(), path, nil, 0)
		if err != nil {
			t.Fatal(err)
		}
		for _, impurity := range impurities(file) {
			t.Errorf("%s: %s", path, impurity)
		}
	}
}

func TestTheScanFindsEachKindOfImpurity(t *testing.T) {
	for source, want := range map[string]string{
		`import "os"; var x = os.Args`:                     "imports os",
		`import "math/rand/v2"; var x = rand.Int()`:        "imports math/rand/v2",
		`import "time"; var x = time.Now()`:                "uses time.Now",
		`import clock "time"; var x = clock.Now()`:         "uses time.Now",
		`import . "time"; var x = Now()`:                   "imports time without a name",
		`import "fmt"; func f() { fmt.Println() }`:         "uses fmt.Println",
		`func f() { go f() }`:                              "starts a goroutine",
		`func f() { println("logged") }`:                   "calls println",
		`import "time"; var x = time.Second; var y, z int`: "",
	} {
		file, err := parser.ParseFile(token.NewFileSet(), "", "package p; "+source, 0)
		if err != nil {
			t.Fatal(err)
		}
		if got := strings.Join(impurities(file), "; "); got != want {
			t.Errorf("impurities of %s are %q, want %q", source, got, want)
		}
	}
}

func impurities(file *ast.File) []string {
	var found []string
	imported := map[string]string{}
	for _, spec := range file.Imports {
		path, _ := strconv.Unquote(spec.Path.Value)
		name := path[strings.LastIndex(path, "/")+1:]
		if spec.Name != nil {
			name = spec.Name.Name
		}
		if name == "." {
			found = append(found, fmt.Sprintf("imports %s without a name", path))
		}
		if _, pure := pureImports[path]; !pure {
			found = append(found, "imports "+path)
			continue
		}
		imported[name] = path
	}
	ast.Inspect(file, func(node ast.Node) bool {
		switch node := node.(type) {
		case *ast.GoStmt:
			found = append(found, "starts a goroutine")
		case *ast.CallExpr:
			if name, ok := node.Fun.(*ast.Ident); ok && (name.Name == "print" || name.Name == "println") {
				found = append(found, "calls "+name.Name)
			}
		case *ast.SelectorExpr:
			name, ok := node.X.(*ast.Ident)
			if !ok {
				return true
			}
			path := imported[name.Name]
			if members := pureImports[path]; members != nil && !slices.Contains(members, node.Sel.Name) {
				found = append(found, fmt.Sprintf("uses %s.%s", path, node.Sel.Name))
			}
		}
		return true
	})
	return found
}
