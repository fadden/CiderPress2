# StuffIt Arsenic Compression #

## Primary References ##

- The source code for "unar", notably:
  https://github.com/ashang/unar/blob/master/XADMaster/XADStuffItArsenicHandle.m
- Matthew T. Russotto's explanation: http://www.russotto.net/arseniccomp.html

## General ##

StuffIt v5.0 introduced Arsenic compression (method 15), labeled in the interface as
"better" compression.  This usually generated smaller output than the default LZ+Huffman
method, but was slower.  The 68K version of StuffIt Deluxe did not include support for
compression, only decompression, so you needed a PowerPC-based Mac to create archives with it.

Files are compressed with RLE, then with the Burrows-Wheeler Transform (BWT) using an arithmetic
encoder and Move-To-Front encoding.  The compressed data stream has an explicit end-of-file
indicator, and includes a CRC-32.

## Details ##

The compressed data begins with a two-byte ASCII signature, "As" (the periodic table symbol for
arsenic), followed by the BWT block size as a 4-bit value, allowing sizes from 512 bytes to 16MB.
These values are compressed with the arithmetic encoder.  When viewed in a hex dump, the
compressed data will start with $42 $C1 $Dx when using the typical 512KB block size.

The header is followed by one or more blocks.  Each block starts with a header that has a
1-bit flag indicating end of file; if nonzero, the only remaining data in the stream is a CRC-32.
Otherwise, the header has a 1-bit "randomization" flag, followed by an N-bit BWT index value,
where N is the block size read earlier.

The block data immediately follows the header.

### RLE and Scrambling ###

Data is first compressed with RLE-4 run-length encoding.  When the same byte appears four or more
times, the length of the run is output in the following byte.  For example, "ff ff ff ff ff ff"
would be output as "ff ff ff ff 02".  Experiments show that the total length of the run generated
by StuffIt Deluxe 6.0 is capped at 255, including the initial 4 bytes, so the largest run value
that will be output is 251.

The output of the run-length encoder is collected in a buffer until the BWT block buffer is
filled.  If this would cut off a run, i.e. there would be four bytes in this buffer and the
run count would be at the start of the next buffer, then the run is disregarded.  This allows the
RLE state to be reset at the start of each block.

BWT doesn't like repetitive sequences, so a bit of scrambling can be applied to the data to
improve compression.  (This is often referred to as "randomization", but that's not quite
accurate.)  This flips the value of the low bit on every few bytes in the RLE output.
(Side note: the Russotto doc notes that bzip2 can also do this, but the bzip2 sources say that as
of v0.9.5 the use of a better sorting algorithm made it unnecessary.)

### BWT and MTF ###

The Burrows-Wheeler Transform (BWT) essentially sorts the block of data in a reversible way.
The data doesn't get larger or smaller, but the new arrangement has a high likelihood of
adjacent bytes being identical.

The reordered data is fed into a Move-To-Front (MTF) encoder.  This maintains a list of all
256 possible byte values.  When a value is seen, it is moved to slot 0, and the rest of the table
is moved down.  This is a simple way to maintain a list in which the most recently seen values
are at or near the top.  The output of the MTF encoder is frequently 0 or a small number.

### Arithmetic Encoding and Zero Counting ###

To encode the MTF output efficiently, we want to be able to encode a run of zero values
efficiently, and encode other values in ways that benefit small values.  Arsenic does
this with an arithmetic encoder and multiple models.

There are nine models, each of which maintains its own state.

 - Initial: used to read/write the file header and block headers.
 - Selector: used to read/write a value that determines how the following symbols are encoded.
 - MTF (7 models): used to read/write data passed to/from the MTF coder.  These handle
   increasingly large symbols.

The data is a series of selector indices and symbols.  Selector values 0/1 are used for
efficient encoding of a run of zeroes.  Selector 2 is a shorthand for the symbol 1.  Selectors 3
through 9 specify the MTF model to use, and are followed by a symbol decoded with that model.
Selector 10 indicates the end of the block has been reached.
