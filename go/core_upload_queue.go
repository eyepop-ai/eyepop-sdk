package eyepop

import (
	"math"
	"slices"
)

const (
	combinedLimit = 8 << 20
	chunkLimit    = 64 << 10
)

type readExtent int

const (
	readChunk readExtent = iota
	readWhole
)

type readState int

const (
	notReading readState = iota
	reading
)

// upload is sent in chunks under the server's credit, or, with extent readWhole, holds back its setSource until all its bytes are read.
type upload struct {
	sourceID string
	// Differs for each send of the source, so that an answer to a read of an earlier send finds no upload.
	token   int
	part    uploadPart
	extent  readExtent
	reading readState
	credit  int64
	sent    int64
}

func (u upload) nextCount() int64 {
	count := min(u.credit, chunkLimit)
	if length, known := u.part.content.size(); known {
		return min(count, length-u.sent)
	}
	return count
}

func (u upload) hasSentAll() bool {
	length, known := u.part.content.size()
	return known && length <= u.sent
}

func (u upload) isFor(sourceID string, member *int64) bool {
	if u.sourceID != sourceID || (u.part.member == nil) != (member == nil) {
		return false
	}
	return member == nil || *member == *u.part.member
}

// uploadQueue holds the uploads in the order their sources were sent.
type uploadQueue struct {
	uploads   []upload
	lastToken int
}

func (q uploadQueue) with(u upload) uploadQueue {
	u.token = q.lastToken + 1
	return uploadQueue{uploads: appended(q.uploads, u), lastToken: u.token}
}

func (q uploadQueue) find(sourceID string, token int) (upload, bool) {
	index := slices.IndexFunc(q.uploads, func(u upload) bool { return u.sourceID == sourceID && u.token == token })
	if index < 0 {
		return upload{}, false
	}
	return q.uploads[index], true
}

func (q uploadQueue) holdsUnsentHeader(sourceID string) bool {
	return slices.ContainsFunc(q.uploads, func(u upload) bool { return u.sourceID == sourceID && u.extent == readWhole })
}

func (q uploadQueue) credited(sourceID string, member *int64, bytes int64) uploadQueue {
	q.uploads = changed(q.uploads, func(u *upload) {
		if u.extent == readChunk && u.isFor(sourceID, member) {
			u.credit += min(bytes, math.MaxInt64-max(u.credit, 0))
		}
	})
	return q
}

// startChunk returns the next upload to read a chunk of. Only the first chunked upload may send, because a chunk frame names no upload.
func (q uploadQueue) startChunk() (uploadQueue, upload, bool) {
	index := slices.IndexFunc(q.uploads, func(u upload) bool { return u.extent == readChunk })
	if index < 0 || q.uploads[index].reading == reading || q.uploads[index].credit <= 0 {
		return q, upload{}, false
	}
	next := q.uploads[index]
	next.reading = reading
	return q.replacing(next), next, true
}

func (q uploadQueue) replacing(fresh upload) uploadQueue {
	q.uploads = changed(q.uploads, func(u *upload) {
		if u.token == fresh.token {
			*u = fresh
		}
	})
	return q
}

func (q uploadQueue) without(token int) uploadQueue {
	q.uploads = removed(q.uploads, func(u upload) bool { return u.token == token })
	return q
}

func (q uploadQueue) withoutSource(id string) uploadQueue {
	q.uploads = removed(q.uploads, func(u upload) bool { return u.sourceID == id })
	return q
}

func (q uploadQueue) cleared() uploadQueue {
	q.uploads = nil
	return q
}
