// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Field;

/// <summary>A retail text substitution token (ff n string slot or fe n number slot) at a character offset.</summary>
public readonly record struct RetailTextToken(int Offset, int Slot, string Kind);

/// <summary>
/// Retail string formatting: substitutes string (ff n) and number (fe n) tokens into converted string table entries.
/// </summary>
public static class RetailText
{
    public static string Fill(
        string text,
        IReadOnlyList<RetailTextToken> tokens,
        string[]? strings = null,
        int[]? numbers = null)
    {
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var token = tokens[i];
            int at = Math.Clamp(token.Offset, 0, text.Length);
            string fill = token.Kind == "string"
                ? (strings != null && token.Slot >= 0 && token.Slot < strings.Length ? strings[token.Slot] : "")
                : token.Kind == "number"
                    ? (numbers != null && token.Slot >= 0 && token.Slot < numbers.Length ? numbers[token.Slot].ToString() : "")
                    : "";
            text = text.Insert(at, fill);
        }
        return text;
    }
}
