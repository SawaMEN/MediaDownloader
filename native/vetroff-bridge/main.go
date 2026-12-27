package main

/*
#include <stdlib.h>
*/
import "C"

import (
	"context"
	"encoding/json"
	"net"
	"strings"
	"sync"
	"unsafe"

	vetroff "github.com/SawaMEN/VetroffProxy"
)

var (
	mu           sync.Mutex
	activeClient *vetroff.Client
	activeCancel context.CancelFunc
	activeAddr   string
	running      bool
)

func writeCString(buf *C.char, bufLen C.int, text string) {
	if buf == nil || bufLen <= 0 {
		return
	}
	maxLen := int(bufLen) - 1
	data := []byte(text)
	if len(data) > maxLen {
		data = data[:maxLen]
	}
	dst := unsafe.Slice((*byte)(unsafe.Pointer(buf)), int(bufLen))
	copy(dst, data)
	dst[len(data)] = 0
}

func stopLocked() {
	if activeCancel != nil {
		activeCancel()
		activeCancel = nil
	}
	if activeClient != nil {
		_ = activeClient.Close()
		activeClient = nil
	}
	activeAddr = ""
	running = false
}

//export VetroffStart
func VetroffStart(linkC *C.char, listenAddrC *C.char, outAddr *C.char, outAddrLen C.int, errBuf *C.char, errBufLen C.int) C.int {
	link := strings.TrimSpace(C.GoString(linkC))
	listenAddr := strings.TrimSpace(C.GoString(listenAddrC))
	if listenAddr == "" {
		listenAddr = "127.0.0.1:10808"
	}

	client, err := vetroff.NewClientFromLink(link)
	if err != nil {
		writeCString(errBuf, errBufLen, err.Error())
		return 1
	}

	listener, err := net.Listen("tcp", listenAddr)
	if err != nil {
		_ = client.Close()
		writeCString(errBuf, errBufLen, err.Error())
		return 2
	}

	ctx, cancel := context.WithCancel(context.Background())
	boundAddr := listener.Addr().String()

	mu.Lock()
	stopLocked()
	activeClient = client
	activeCancel = cancel
	activeAddr = boundAddr
	running = true
	mu.Unlock()

	go func() {
		_ = client.ServeSOCKSContext(ctx, listener)
		mu.Lock()
		if activeClient == client {
			activeClient = nil
			activeCancel = nil
			activeAddr = ""
			running = false
		}
		mu.Unlock()
	}()

	writeCString(outAddr, outAddrLen, boundAddr)
	return 0
}

//export VetroffStop
func VetroffStop() {
	mu.Lock()
	stopLocked()
	mu.Unlock()
}

//export VetroffIsRunning
func VetroffIsRunning() C.int {
	mu.Lock()
	defer mu.Unlock()
	if running {
		return 1
	}
	return 0
}

//export VetroffValidateLink
func VetroffValidateLink(linkC *C.char, errBuf *C.char, errBufLen C.int) C.int {
	link := strings.TrimSpace(C.GoString(linkC))
	if err := vetroff.ValidateClientLink(link); err != nil {
		writeCString(errBuf, errBufLen, err.Error())
		return 1
	}
	return 0
}

//export VetroffGetSnapshot
func VetroffGetSnapshot(outBuf *C.char, outBufLen C.int) C.int {
	mu.Lock()
	c := activeClient
	isRun := running
	mu.Unlock()

	if !isRun || c == nil {
		return 1
	}

	snap := c.Snapshot()
	raw, err := json.Marshal(snap)
	if err != nil {
		return 2
	}

	writeCString(outBuf, outBufLen, string(raw))
	return 0
}

func main() {}
