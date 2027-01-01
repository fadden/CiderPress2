# StuffIt Archive Format #

## Primary References ##

- StuffIt 1.5 User's Guide
- Wiki archive for "theunarchiver": https://code.google.com/archive/p/theunarchiver/wikis
- The source code for "unar", notably:
  https://github.com/ashang/unar/blob/master/XADMaster/XADStuffItParser.m and
  https://github.com/ashang/unar/blob/master/XADMaster/XADStuffIt5Parser.m

## General ##

[StuffIt](https://en.wikipedia.org/wiki/StuffIt) is a data archiving application developed for
the Macintosh by Raymond Lau.  Development began in mid-1987.  The program was distributed as
shareware until version 1.5.1 in 1988, after which the program was split into StuffIt Classic
(shareware) and StuffIt Deluxe (commercial), with the latter published by the newly-formed Aladdin
Systems.  A limited version of the application that could only unpack archives, called StuffIt
Expander, was bundled with Mac OS for several years.  The program was published in various
incarnations until it was discontinued in 2020.

The file format for v1.5 was described in detail in the User's Guide, but the (significant) changes
to v5 were not published.  A major update, the "StuffIt X" format, was introduced in 2002.  The
compression algorithms used in early versions of the software are identical to those used in other
programs, but the algorithms used in later versions tend to be heavily customized.

StuffIt archives found on the Internet typically use the ".sit" extension.  StuffIt X files
use ".sitx", and self-extracting archives use ".sea".  On HFS, archives used the creator `SIT!`
with file type `SIT!` (StuffIt 1.5), `SITD` (StuffIt 4.5) or `SIT5` (StuffIt 5.0).  Archives are
frequently found wrapped with [MacBinary](MacBinary-notes.md), and suffixed ".sit.bin", though
sometimes the ".bin" isn't added.

Support for various compression algorithms was added over the years.  Early versions implemented
RLE, simple Huffman, and LZC.  Later versions used LZ77+Huffman, BWT, PPM, and others.

Because the format is proprietary, relatively few programs (other than those developed by Aladdin
or its successors) can unpack v5+ StuffIt archives.  One of the few is
"[The Unarchiver](https://theunarchiver.com/command-line)", an open-source project based in
part on an Amiga unarchiving system called [XAD](https://en.wikipedia.org/wiki/XAD_(software)).

## File Structure (pre-v5) ##

StuffIt archives begin with a fixed-length archive header, followed by file records.  Each record
starts with a fixed-length file header, followed by the compressed resource fork data, and then
the compressed data fork data.

All multi-byte values are in big-endian order.

Archive header (22 bytes):
```
+$00 / 4: signature ("SIT!")
+$04 / 2: number of files at the top level of the archive
+$06 / 4: length of entire archive file, including this header
+$0a / 4: signature2 ("rLau")
+$0e / 1: version number (1 for <= v1.5, 2 for v1.6 - v4.5)
+$0f / 7: reserved
```

File header (112 bytes):
```
+$00 / 1: resource fork compression method
+$01 / 1: data fork compression method
+$02 /64: filename, stored as a length byte followed by text
+$42 / 4: file type
+$46 / 4: creator
+$4a / 2: Finder flags (from FInfo block)
+$4c / 4: creation date
+$50 / 4: modification date
+$54 / 4: uncompressed resource fork length
+$58 / 4: uncompressed data fork length
+$5c / 4: compressed resource fork length
+$60 / 4: compressed data fork length
+$64 / 2: CRC-16/ARC of uncompressed resource fork
+$66 / 2: CRC-16/ARC of uncompressed data fork
+$68 / 1: rPad (used for encrypted entries)
+$69 / 1: dPad (used for encrypted entries)
+$6a / 4: reserved
+$6e / 2: CRC-16/ARC of previous bytes in this header
```

Filenames use the Macintosh character set, e.g. Mac OS Roman.  Multiple files may have the same
name (the application will offer to add another entry with the same name, or replace the
existing one).

Timestamps are in HFS/MFS format, i.e. unsigned 32-bit values indicating the time in seconds since
midnight on Jan 1, 1904, in local time.

The meaning of the compression method field is described in a later section, but note that
bit 4 (the value 16) indicates an encrypted entry, while methods 32 and 33 are used to indicate
"startFolder" and "endFolder", respectively.

The "label" feature, which allows color-coding entries, is the same as the Finder's "label"
feature.  The value is stored in the Finder flags.  The "invisible" flag is also stored here.
Note there is no field that stores the file's read-only access status.

There is no way to indicate that an entry doesn't have a resource fork, but it's reasonable to
assume that an entry with a zero-length resource fork actually has no fork.

The archive file's resource fork is used to store file comments, in a plain-text `SitC` resource.

### Hierarchy Maintained Folder (HMF) ###

File headers have a fixed-width field for the filename, which is fine for a flat filesystem but
comes up short on a system with subdirectories.  StuffIt 1.5 added the ability to preserve
directory layouts, using a feature called Hierarchy Maintained Folder (HMF).

HMF creates a hierarchical structure within the archive.  Folders are represented as a
"startFolder" entry, followed by the records for the files contained within the folder, and
ending with an "endFolder" entry.  The data between the start/end entries is essentially a
complete StuffIt archive without the archive header.

Deeper hierarchies are handled by creating folder entries inside other folder entries.

The "startFolder" entry has compression type 32, the "endFolder" entry has compression type 33.
The resource fork lengths are set to zero.  The uncompressed data fork length is set to the sum
of the uncompressed lengths of all forks in all entries in the directory, and the compressed data
fork length is set to the total length of data needed to store all entries in the folder (including
the record headers and the endFolder header).  This system maintains backward compatibility: a
pre-v1.5 version of StuffIt would see the unknown compression types, and skip over the folder and
its contents entirely by seeking forward using the compressed length.  The `numFiles` entry in the
archive header only counts the top-level folder contents for similar reasons.

Some fields in start/end folder entries have undefined values, notably file type, creator,
and the fork CRCs (where "undefined" means "generally nonzero values that may or may not be
deliberately chosen or meaningful in some way").  The data length and comp data length fields in
the endFolder entry may match up with startFolder or may be wildly different (e.g. for empty
folders).  The filename stored in the endFolder entry may not match startFolder, and often holds
the last top-level folder seen.


## File Structure (v5+) ##

The file format generated by StuffIt version 5 and later is proprietary.  Much information about
this format has been determined through reverse-engineering, primarily by the contributors to the
XAD/unar utility, but the meaning of some fields is still uncertain.

The general form has a similar feel to the earlier format, with entries arranged in a hierarchical
structure, but it now includes per-file comments and treats resource forks as optional.

Archive header (100 bytes):
```
+$00 /80: header, text string starting with "StuffIt (c)1997-"
+$50 / 2: (unknown)
+$52 / 1: version (must be 5)
+$53 / 1: flags
+$54 / 4: total length of archive file
+$58 / 4: (unknown)
+$5c / 2: number of entries in archive
+$5e / 4: offset to first entry (i.e. size of this header, including optional fields)
+$62 / 2: CRC-16/ARC of archive header? (full header with this field zeroed?)
```

The `flags` field is a bit vector:
```
  $10 - if set, archive header has an additional 14 bytes (unknown purpose)
  $20 - if set, archive header has a comment; 16-bit length and buffer length appended to header
  $40 - if set, archive header has a 16-bit count, followed by that many 20-byte structs
  $80 - if set, archive is encrypted (8-bit hash size appended to header)
```

If (flag & 0x10), advance 14 bytes.  The meaning of this section is unknown.

If (flag & 0x20), a comment for this entry is present.  Two lengths are stored.  This will be at
offset $64 or $72:
```
+$72 / 2: comment length
+$74 / 2: comment pad length (i.e. unused space in the comment area)
```

If (flag & 0x80), the archive is encrypted.  The next byte in the header is the length of the
hash data in bytes - should be 5 - followed immediately by that many bytes of data.

If (flag & 0x40), the header contains a 16-bit count, followed by that many instances of a
20-byte structure.  Purpose unknown.

Finally, if a file-entry comment was noted earlier, the comment text will appear, followed by
some pad bytes so the archive doesn't have to be resized if the comment gets shorter or a little
longer.  Comments use the Mac OS character set (not UTF-8), with carriage returns ($0d) as line
separators.

Applications that aren't interested in the optional fields can just read the fixed-length header
and then seek to the first entry.

The archive header is followed by a series of entries for files and folders.  These records
are variable length.

Each record has two main parts:
```
+$00 / 4: signature ($a5 a5 a5 a5)
+$04 / 1: version
+$05 / 1: (unknown)
+$06 / 2: length of first section of this header
+$08 / 1: (unknown)
+$09 / 1: record type / flags
+$0a / 4: creation date
+$0e / 4: modification date
+$12 / 4: file offset of previous entry, or 0 if first entry
+$16 / 4: file offset of next entry, or 0 if last entry
+$1a / 4: file offset of folder entry, or 0 if not inside a folder
+$1e / 2: filename length
+$20 / 2: header CRC?
+$22 / 4: uncompressed data fork length (for folder, is ?)
+$26 / 4: compressed data fork length (for folder, is sum of contained files?)
+$2a / 2: data fork CRC-16/ARC
+$2c / 2: (unknown)
(if folder)
  +$2e / 2: number of files
  (if data fork length is $ffffffff, stop here)
(if regular file)
  +$2e / 1: data fork compression method
  +$2f / 1: password key length (should be 0 or 5)
  +$30 /kl: password key data, if encrypted
+$xx /nn: filename (UTF-8)
(check header length field at +$06 to see if next section exists)
  +$xx / 2: comment buffer length
  +$xx / 2: (unknown)
  +$xx /nn: comment data
```

This is immediately followed by a second section:
```
+$00 / 2: more flags; if bit $01 is set, a resource fork is present
+$02 / 2: (unknown)
+$04 / 4: file type
+$08 / 4: creator
+$0c / 2: Finder flags
+$0e /??: gap of 22 bytes if version at +$04 is 1, or 18 bytes otherwise
(if has resource fork)
  +$xx / 4: uncompressed resource fork length
  +$xx / 4: compressed resource fork length
  +$xx / 2: resource fork CRC-16/ARC
  +$xx / 2: (unknown)
  +$xx / 1: resource fork compression method
  +$xx / 1: password key length (should be 0 or 5)
  +$xx /kl: password key data, if encrypted
```

This is followed by the compressed resource fork data, then the compressed data fork data.

The case where the data fork length is -1 ($ffffffff) appears to be an "end folder" entry.  If
tracking start/end folder entries is undesirable, it's possible to form the hierachy by using
the folder entry file offset field as a pointer.

The Arsenic (method 15) compression format includes a CRC-32 at the end of the data.  The CRC
in the record header is not calculated in this case.


## File Structure (StuffIt X) ##

The file format is proprietary.  It uses a complicated format with encoded "elements".  See
https://code.google.com/archive/p/theunarchiver/wikis/SitxSpecs.wiki for an overview.


## Self-Extracting Archives ##

Some versions of StuffIt can create self-extracting archives, which were customarily wrapped with
MacBinary or BinHex to preserve the file type data.  The ".sea" format is not documented.


## Compression Algorithms ##

Only methods 1-3 were supported by StuffIt v1.5.1, but later algorithms do appear in archives with
the pre-v5 layout.  Method 13 seems to be fairly common in both types of archives.

- 0: (uncompressed)
- 1: [RLE-90](../Comp/RLE90-notes.md).
- 2: [LZC](../Comp/LZC-notes.md). Output matches the old "compress" command, but the three-byte
     header is omitted.  It always uses max 14-bit codes with block compression enabled.
- 3: [Huffman](../Comp/StuffHuff-notes.md). Simple byte-based Huffman encoding.
- 5: LZAH.
- 6: Fixed Huffman.
- 8: MW (an LZW variant).
- 13: [LZ+Huffman](../Comp/StuffLZHuff-notes.md).  A custom LZ77 + Huffman encoder, introduced
      in version 3.0.
- 14: Installer package; was initially a simple LZ+Huffman variant, but was replaced with
      Deflate in v5.0.
- 15: [Arsenic](../Comp/Arsenic-notes.md) (RLE + BWT + arithmetic encoding), introduced in v5.0.
- 32: (marks start of a folder)
- 33: (marks end of folder)

Bit 4 (value=16) is set if the entry is encrypted.

StuffIt v1.5 tried RLE, LZC, and Huffman, and kept whichever worked best.  Later versions switched
to LZ+Huffman, which generally outperforms the others.  StuffIt v5 archives seem to use only
LZ+Huffman or Arsenic.  It's unclear when methods 5, 6, and 8 were used.  StuffIt X employs
additional, proprietary methods.
