package eyepop

// start sends a source, or asks for the bytes that must go in one frame with its setSource.
func (t *transition) start(s openSource, as sendState) {
	t.markSent(s.id, as)
	header := s.source.headerFor(s.id)
	content, length, combined := s.source.sentCombined()
	if !combined {
		t.send(header)
		for _, part := range s.source.uploads {
			t.state.uploads = t.state.uploads.with(upload{sourceID: s.id, part: part, extent: readChunk})
		}
		return
	}
	if bytes, ok := content.(bytesContent); ok {
		t.emit(sendOutput{combinedFrame(header, bytes)})
		return
	}
	whole := upload{sourceID: s.id, part: uploadPart{content: content}, extent: readWhole, reading: reading}
	t.state.uploads = t.state.uploads.with(whole)
	whole.token = t.state.uploads.lastToken
	t.requestRead(whole, length)
}

func (t *transition) requestRead(u upload, count int64) {
	t.emit(readUploadOutput{
		socketStamp: socketStamp{t.state.epoch},
		sourceID:    u.sourceID,
		token:       u.token,
		member:      u.part.member,
		content:     u.part.content,
		count:       count,
		extent:      u.extent,
	})
}

func (t *transition) creditUpload(sourceID string, member *int64, bytes int64) {
	t.state.uploads = t.state.uploads.credited(sourceID, member, bytes)
	t.readNextChunk()
}

func (t *transition) readNextChunk() {
	uploads, next, ok := t.state.uploads.startChunk()
	if !ok {
		return
	}
	t.state.uploads = uploads
	t.requestRead(next, next.nextCount())
}

// The next upload may wait for the ones dropped here.
func (t *transition) dropUploads(sourceID string) {
	t.state.uploads = t.state.uploads.withoutSource(sourceID)
	t.readNextChunk()
}

func (in uploadReadInput) apply(t *transition) {
	read, ok := t.state.uploads.find(in.sourceID, in.token)
	if !ok || t.state.phase != phaseOpen {
		return
	}
	if read.extent == readWhole {
		s, _ := t.source(in.sourceID)
		t.state.uploads = t.state.uploads.without(read.token)
		t.emit(sendOutput{combinedFrame(s.source.headerFor(s.id), in.data)})
		return
	}
	if len(in.data) > 0 {
		t.emit(sendOutput{chunkFrame(in.data)})
	}
	size := int64(len(in.data))
	read.credit -= size
	read.sent += size
	read.reading = notReading
	// With a known length the upload is over when its bytes are sent. To wait for an empty read would stall without credit.
	if in.atEnd || read.hasSentAll() {
		t.send(uploaded{ID: read.sourceID, Member: read.part.member})
		t.state.uploads = t.state.uploads.without(read.token)
	} else {
		t.state.uploads = t.state.uploads.replacing(read)
	}
	t.readNextChunk()
}

func (in uploadFailedInput) apply(t *transition) {
	if _, ok := t.state.uploads.find(in.sourceID, in.token); !ok || t.state.phase != phaseOpen {
		return
	}
	t.changeSource(in.sourceID, func(s *openSource) {
		if !s.isCancelled() {
			s.stop = streamFailed{in.cause}
		}
	})
	t.stopOnServer(in.sourceID)
}
