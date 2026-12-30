// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Text.Json;

namespace DealOrForce.Simulation;

internal enum SaveTransferError { None, Cancelled, NotFound, Changed, Unsupported, Incompatible, TooLarge, Invalid, NoSpace, Io }

internal sealed class TransferFailure(SaveTransferError code) : Exception
{
    internal static void Require(bool valid, SaveTransferError error = SaveTransferError.Invalid)
    {
        if (!valid) throw new TransferFailure(error);
    }

    private SaveTransferError Code => code;

    internal static SaveTransferError Try(Action action)
    {
        try { action(); return SaveTransferError.None; }
        catch (TransferFailure failed) { return failed.Code; }
        catch (OperationCanceledException) { return SaveTransferError.Cancelled; }
        catch (IOException io) when ((io.HResult & 0xFFFF) is 28 or 39 or 112 or 122)
        {
            return SaveTransferError.NoSpace;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or
            JsonException or OverflowException or FormatException or System.Text.DecoderFallbackException)
        {
            return SaveTransferError.Invalid;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or InvalidOperationException or System.Security.SecurityException)
        {
            return SaveTransferError.Io;
        }
    }
}
