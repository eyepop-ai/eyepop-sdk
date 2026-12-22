package eyepop

import (
	"io"
	"slices"
	"strings"
)

// media is a closed union of what a source processes. describe writes the media into a setSource and returns the uploads it needs.
type media interface {
	describe(header *setSource) ([]uploadPart, *sdkError)
}

// memberMedia is the media that a group may hold.
type memberMedia interface {
	media
	asMember() (groupMember, *sdkError)
}

type urlMedia struct{ address string }

type assetMedia struct{ uuid string }

type uploadMedia struct {
	contentType string
	content     uploadContent
}

type groupMedia struct{ members []memberMedia }

// uploadContent is a closed union of where the bytes of an upload come from. The core only asks for its size.
type uploadContent interface {
	size() (length int64, known bool)
}

// bytesContent belongs to the caller, who must not write it until the Run ends.
type bytesContent []byte

// streamContent opens a new stream each time, because a reconnect sends the upload again.
type streamContent struct {
	open   func() (io.ReadCloser, error)
	length *int64
}

func (c bytesContent) size() (int64, bool) { return int64(len(c)), true }

func (c streamContent) size() (int64, bool) {
	if c.length == nil {
		return 0, false
	}
	return *c.length, true
}

// withOwnLength copies the length, so that a later write by the caller cannot change it.
func withOwnLength(content uploadContent) uploadContent {
	stream, ok := content.(streamContent)
	if !ok || stream.length == nil {
		return content
	}
	length := *stream.length
	stream.length = &length
	return stream
}

// uploadPart is one upload of a source. member is its place in a group, or nil when it is the whole source.
type uploadPart struct {
	member  *int64
	content uploadContent
}

type sourceOptions struct {
	params []ComponentParams
	roi    Roi
	camera *Camera
	fps    string
	live   bool
	mode   setSourceMode
}

// source is made by newSource. Its header holds everything but the id, which the core assigns.
type source struct {
	header  setSource
	uploads []uploadPart
}

func newSource(m media, options sourceOptions) (source, error) {
	header := setSource{ID: unassignedID, Params: options.params, Camera: options.camera}
	if options.roi != nil {
		header.Roi = &options.roi
	}
	if options.fps != "" {
		header.Fps = &options.fps
	}
	if options.live {
		header.Live = &options.live
	}
	if options.mode != "" {
		header.Mode = &options.mode
	}
	uploads, refusal := m.describe(&header)
	if refusal != nil {
		return source{}, refusal
	}
	copied, err := snapshot(header, setSourceFromJSON)
	if err != nil {
		return source{}, invalidConfig("the source holds a value the protocol cannot carry")
	}
	for i := range uploads {
		uploads[i].content = withOwnLength(uploads[i].content)
	}
	return source{header: copied, uploads: uploads}, nil
}

func (s source) headerFor(id string) setSource {
	s.header.ID = id
	return s.header
}

// isLive: a stream url is live by itself, as on the server, and false is never sent. A group is never live.
func (s source) isLive() bool {
	if s.header.Group != nil {
		return false
	}
	isSetLive := s.header.Live != nil && *s.header.Live
	return isSetLive || s.header.URL != nil && isStreamURL(*s.header.URL)
}

func isStreamURL(address string) bool {
	scheme, _, found := strings.Cut(address, "://")
	return found && slices.Contains([]string{"rtsp", "rtsps", "rtmp", "rtmps"}, strings.ToLower(scheme))
}

func (s source) preempts() bool {
	return s.header.Mode != nil && *s.header.Mode == setSourceModePreempt
}

// sentCombined returns the content that goes in one frame with the header. A group never does, whatever its size.
func (s source) sentCombined() (content uploadContent, length int64, ok bool) {
	if len(s.uploads) != 1 || s.uploads[0].member != nil {
		return nil, 0, false
	}
	length, known := s.uploads[0].content.size()
	return s.uploads[0].content, length, known && length <= combinedLimit
}

func (m urlMedia) describe(header *setSource) ([]uploadPart, *sdkError) {
	if isBlank(m.address) {
		return nil, invalidConfig("a URL source needs an address")
	}
	header.URL = &m.address
	return nil, nil
}

func (m urlMedia) asMember() (groupMember, *sdkError) {
	if isBlank(m.address) {
		return nil, invalidConfig("a URL source needs an address")
	}
	return groupMemberUrl{URL: m.address}, nil
}

func (m assetMedia) describe(header *setSource) ([]uploadPart, *sdkError) {
	if isBlank(m.uuid) {
		return nil, invalidConfig("an asset source needs an asset UUID")
	}
	header.AssetUUID = &m.uuid
	return nil, nil
}

func (m uploadMedia) describe(header *setSource) ([]uploadPart, *sdkError) {
	if refusal := m.refusal(); refusal != nil {
		return nil, refusal
	}
	header.Upload = &setSourceUpload{ContentType: m.contentType}
	return []uploadPart{{content: m.content}}, nil
}

// A member states no length: the server takes the bytes of a member only from a combined group, and these go in chunks.
func (m uploadMedia) asMember() (groupMember, *sdkError) {
	if refusal := m.refusal(); refusal != nil {
		return nil, refusal
	}
	return groupMemberUpload{Upload: groupMemberUploadUpload{ContentType: m.contentType}}, nil
}

func (m uploadMedia) refusal() *sdkError {
	if isBlank(m.contentType) {
		return invalidConfig("an upload needs a content type")
	}
	if m.content == nil {
		return invalidConfig("an upload needs content")
	}
	if length, _ := m.content.size(); length < 0 {
		return invalidConfig("an upload length cannot be negative")
	}
	return nil
}

func (m groupMedia) describe(header *setSource) ([]uploadPart, *sdkError) {
	if len(m.members) == 0 {
		return nil, invalidConfig("a group needs members")
	}
	var uploads []uploadPart
	for i, member := range m.members {
		if member == nil {
			return nil, invalidConfig("a group member is nil")
		}
		described, refusal := member.asMember()
		if refusal != nil {
			return nil, refusal
		}
		header.Group = append(header.Group, described)
		if upload, ok := member.(uploadMedia); ok {
			index := int64(i)
			uploads = append(uploads, uploadPart{member: &index, content: upload.content})
		}
	}
	return uploads, nil
}

func isBlank(text string) bool { return strings.TrimSpace(text) == "" }
