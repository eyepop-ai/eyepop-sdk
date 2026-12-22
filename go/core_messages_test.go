package eyepop

import (
	"fmt"
	"go/ast"
	"go/parser"
	"go/token"
	"slices"
	"strings"
	"testing"
)

func TestTheCoreHandlesEveryGeneratedMessage(t *testing.T) {
	id := "2"
	messages := []message{
		result{ID: id}, pong{ID: id}, send{ID: id}, credit{ID: id}, done{}, unknownMessage{},
		StartMessage{ID: id}, PredictionMessage{ID: id}, DroppedMessage{ID: id}, UsageMessage{ID: id},
		EndMessage{ID: id, Reason: EndMessageReasonStopped}, errorMessage{ID: &id},
	}
	var handled []string
	for _, m := range messages {
		name := strings.TrimPrefix(fmt.Sprintf("%T", m), "eyepop.")
		handled = append(handled, name)
		s := openedSession(t)
		s.setURL()

		s.heard(m)

		if s.state.diagnostics.malformed != 0 {
			t.Errorf("%s: %s", name, s.state.diagnostics.lastMalformed)
		}
		if _, ok := m.(RunMessage); ok && only[deliverOutput](s).runID != id {
			t.Errorf("%s did not reach its Run", name)
		}
	}
	slices.Sort(handled)
	if generated := typesWithMethod(t, "isMessage"); !slices.Equal(handled, generated) {
		t.Fatalf("this test feeds %v, and the generated messages are %v", handled, generated)
	}
}

// typesWithMethod lists the generated types that a closed union holds, by its marker method.
func typesWithMethod(t *testing.T, marker string) []string {
	t.Helper()
	file, err := parser.ParseFile(token.NewFileSet(), "protocol.go", nil, 0)
	if err != nil {
		t.Fatal(err)
	}
	var names []string
	for _, declaration := range file.Decls {
		if method, ok := declaration.(*ast.FuncDecl); ok && method.Recv != nil && method.Name.Name == marker {
			names = append(names, method.Recv.List[0].Type.(*ast.Ident).Name)
		}
	}
	slices.Sort(names)
	return names
}

func TestAMessageForAnIDThatIsNotOpenIsIgnored(t *testing.T) {
	other := "999"
	for _, m := range []message{
		result{ID: other}, pong{ID: other}, credit{ID: other, Bytes: 1000}, send{ID: other, Credit: 1000},
		DroppedMessage{ID: other, Count: 1}, EndMessage{ID: other, Reason: EndMessageReasonEos}, done{}, unknownMessage{},
	} {
		s := openedSession(t)
		s.ping()
		s.setUpload(streamContent{})
		before := s.state

		s.heard(m)

		s.expectNoOutput()
		expectSameState(t, s.state, before)
	}
}

func TestAnErrorWithNoIDIsTheLastErrorAndReachesNoRunOrCommand(t *testing.T) {
	s := openedSession(t)
	s.setURL()

	s.heard(errorMessage{Error: "internal", Message: "a group is never live"})

	s.expectNoOutput()
	expect(t, "the last error", causeOf(s.state.diagnostics.lastError), causeCase{Kind: "command_rejected", ErrorCode: "internal"})
	if text := s.state.diagnostics.lastError.Error(); !strings.Contains(text, "a group is never live") {
		t.Fatalf("the text %q leaves out the server's reason", text)
	}
}
