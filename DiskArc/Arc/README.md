# Archive Implementations #

This directory holds implementations of various file archive formats.  Start with the IArchive
class to understand the interfaces.

## Adding New Implementations ##

All archive implementations have classes that implement two interfaces:

 - IArchive
 - IFileEntryExt

Reading from archives is handled by ArcReadStream, which is generic.

Suggested procedure:

 - Start by defining place-holder implementations for both interfaces.
 - Write the code that scans the contents of the archive.
 - Add an entry to FileAnalyzer, so the archives are automatically detected.
 - Update DAExtensions as appropriate.
 - Write "prefab" tests that read the contents of existing archives.  Add the tests and some
   sample archives to the test set.
 - Write the code that extracts files and handles file attribute queries.  Add tests.

For a read-only implementation, you're mostly done.  For read-write:

 - Implement transactions.  This is somewhat complicated, so it's best to follow the pattern
   in a similar archive format.

Update general tests and the applications:

 - Add driver to TestArcInterfaces.
 - Update the archive-specific commands in "cp2", like `create-file-archive`.

## R/W Notes ##

What we would like to do is to create a parallel set of IFileEntry objects when the transaction
is opened, perform the modifications on that set, and then do a full replace of the original
set with the new set when the transaction is committed.  Unfortunately, it's very convenient for
applications to be able to hold on to IFileEntry objects across a commit, so what we actually do
is create the parallel set and then copy the new contents into the existing objects during commit.

This makes the code a bit more complicated, because when the transaction is opened we give every
IFileEntry object a reference to a "change object" that holds the updated state.  We continue to
pass the original object around just about everywhere, because that's what's coming to us through
the API calls.  It's only during the commit action that we really start passing change objects
around as arguments.

Newly-created records reference themselves as the change object, so they are both "original" and
"change" at the same time.  The ChangeObject reference in a file entry will be null if a
transaction isn't open, or if the file entry has been marked for deletion.  It will also be null
in the change object itself, unless the file entry is newly created.

The situation is incrementally worse for StuffIt, which has to manage an explicit hierarchy rather
than a simple linear list.  If we keep links to parents and children in the file entry objects,
any traversal operation needs to specify whether the original or changed tree should be accessed,
because as mentioned earlier, references to the original object are almost always used.
