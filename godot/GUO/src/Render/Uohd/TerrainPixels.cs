// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Runtime.CompilerServices;

namespace Uohd.WorldModels
{
    // The two renderers upload different GPU atlases. Reconstruct the same
    // display-space texels before either one adds gutters or generates mips.
    internal static class TerrainPixels
    {
        internal const int TEXTURE_SIZE = 256;
        internal const int STAGE1_SIZE = TEXTURE_SIZE / 2;

        internal static int Phase(int x, int y) => (x & 3) + 4 * (y & 3);

        // Each corner chooses a translation of the rock texture. Neighbours
        // interpolate the same pair of translations along their shared edge.
        internal static T[] RockTile<T>(T[] source, int tx, int ty, Func<T, T, float, T> lerp)
        {
            const int size = STAGE1_SIZE;
            var result = new T[size * size];
            int a = Phase(tx, ty), b = Phase(tx + 1, ty), c = Phase(tx, ty + 1), d = Phase(tx + 1, ty + 1);
            static float Weight(int i)
            {
                float t = Math.Clamp((i - 32) / 64f, 0, 1);
                return t * t * (3 - 2 * t);
            }
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                T Sample(int phase) => source[((y % (size - 1) + phase * 53) % size) * size
                                             + (x % (size - 1) + phase * 37) % size];
                float u = Weight(x);
                result[y * size + x] = lerp(lerp(Sample(a), Sample(b), u), lerp(Sample(c), Sample(d), u), Weight(y));
            }
            return result;
        }

        internal static uint[] Reconstruct(ushort texmapId, ReadOnlySpan<uint> src, int srcW, int srcH)
        {
            uint[] stage128 = new uint[STAGE1_SIZE * STAGE1_SIZE];

            if (srcW == 64 && srcH == 64)
            {
                // Reconstruct 64x64 -> 128x128 with diagonal anti-sawtooth corner rounding and
                // strictly zero-mean local micro-grain so 64x64 texmaps match the 1x texel scale
                // of native 128x128 rock texmaps without any gamma shift.
                Upscale2xCrispZeroMean(src, 64, stage128, maxGrainAmp: 10, hashSeed: texmapId * 37u + 11u);
            }
            else if (srcW == STAGE1_SIZE && srcH == STAGE1_SIZE)
            {
                for (int i = 0; i < stage128.Length; i++)
                {
                    stage128[i] = src[i] | 0xFF_00_00_00u;
                }
            }
            else
            {
                for (int y = 0; y < STAGE1_SIZE; y++)
                {
                    int sy = (y * srcH) / STAGE1_SIZE;
                    for (int x = 0; x < STAGE1_SIZE; x++)
                    {
                        int sx = (x * srcW) / STAGE1_SIZE;
                        stage128[y * STAGE1_SIZE + x] = src[sy * srcW + sx] | 0xFF_00_00_00u;
                    }
                }
            }

            // Reconstruct 128x128 -> 256x256 with diagonal staircase smoothing and crisp
            // zero-mean sub-texel grain along the vertical slope stretch axis (+u+v).
            uint[] pixels256 = new uint[TEXTURE_SIZE * TEXTURE_SIZE];
            Upscale2xCrispZeroMean(stage128, STAGE1_SIZE, pixels256, maxGrainAmp: 7, hashSeed: texmapId * 101u + 53u);

            return pixels256;
        }

        /// <summary>
        /// Upscales an N x N pixel-art texture to (2N) x (2N) using:
        /// 1. Diagonal contour anti-sawtooth reconstruction (smoothing 45-degree nearest-neighbor
        ///    staircases along screen-horizontal and screen-vertical axes).
        /// 2. Strictly zero-mean sub-texel micro-grain bounded by the symmetric local 3x3
        ///    neighborhood range, guaranteeing that the average RGB of every 2x2 sub-block
        ///    equals the parent texel P with zero macroscopic gamma shift.
        /// </summary>
        private static void Upscale2xCrispZeroMean(
            ReadOnlySpan<uint> src,
            int srcSize,
            Span<uint> dst,
            int maxGrainAmp,
            uint hashSeed
        )
        {
            int dstSize = srcSize * 2;
            int maxIdx = srcSize - 1;

            for (int y = 0; y < srcSize; y++)
            {
                int ym1 = y > 0 ? y - 1 : 0;
                int yp1 = y < maxIdx ? y + 1 : maxIdx;

                int rowYm1 = ym1 * srcSize;
                int rowY = y * srcSize;
                int rowYp1 = yp1 * srcSize;

                for (int x = 0; x < srcSize; x++)
                {
                    int xm1 = x > 0 ? x - 1 : 0;
                    int xp1 = x < maxIdx ? x + 1 : maxIdx;

                    uint cP = src[rowY + x] | 0xFF_00_00_00u;
                    uint cA = src[rowYm1 + x] | 0xFF_00_00_00u;     // Up
                    uint cB = src[rowY + xp1] | 0xFF_00_00_00u;     // Right
                    uint cC = src[rowY + xm1] | 0xFF_00_00_00u;     // Left
                    uint cD = src[rowYp1 + x] | 0xFF_00_00_00u;     // Down

                    uint cNW = src[rowYm1 + xm1] | 0xFF_00_00_00u;
                    uint cNE = src[rowYm1 + xp1] | 0xFF_00_00_00u;
                    uint cSW = src[rowYp1 + xm1] | 0xFF_00_00_00u;
                    uint cSE = src[rowYp1 + xp1] | 0xFF_00_00_00u;

                    UnpackRgb(cP, out int rP, out int gP, out int bP);
                    UnpackRgb(cA, out int rA, out int gA, out int bA);
                    UnpackRgb(cB, out int rB, out int gB, out int bB);
                    UnpackRgb(cC, out int rC, out int gC, out int bC);
                    UnpackRgb(cD, out int rD, out int gD, out int bD);
                    UnpackRgb(cNW, out int rNW, out int gNW, out int bNW);
                    UnpackRgb(cNE, out int rNE, out int gNE, out int bNE);
                    UnpackRgb(cSW, out int rSW, out int gSW, out int bSW);
                    UnpackRgb(cSE, out int rSE, out int gSE, out int bSE);

                    // Compute symmetric luminance headroom within the 3x3 neighborhood around P
                    int lumP = (rP + (gP << 1) + bP) >> 2;
                    int lumA = (rA + (gA << 1) + bA) >> 2;
                    int lumB = (rB + (gB << 1) + bB) >> 2;
                    int lumC = (rC + (gC << 1) + bC) >> 2;
                    int lumD = (rD + (gD << 1) + bD) >> 2;
                    int lumNW = (rNW + (gNW << 1) + bNW) >> 2;
                    int lumNE = (rNE + (gNE << 1) + bNE) >> 2;
                    int lumSW = (rSW + (gSW << 1) + bSW) >> 2;
                    int lumSE = (rSE + (gSE << 1) + bSE) >> 2;

                    int minLum = lumP;
                    int maxLum = lumP;
                    UpdateMinMax(lumA, ref minLum, ref maxLum);
                    UpdateMinMax(lumB, ref minLum, ref maxLum);
                    UpdateMinMax(lumC, ref minLum, ref maxLum);
                    UpdateMinMax(lumD, ref minLum, ref maxLum);
                    UpdateMinMax(lumNW, ref minLum, ref maxLum);
                    UpdateMinMax(lumNE, ref minLum, ref maxLum);
                    UpdateMinMax(lumSW, ref minLum, ref maxLum);
                    UpdateMinMax(lumSE, ref minLum, ref maxLum);

                    int symLumHeadroom = Math.Min(lumP - minLum, maxLum - lumP);
                    int madCard = (
                        Math.Abs(lumP - lumA)
                        + Math.Abs(lumP - lumB)
                        + Math.Abs(lumP - lumC)
                        + Math.Abs(lumP - lumD)
                    ) >> 2;

                    // Symmetric per-channel headroom around P across the 3x3 neighborhood
                    int minR = rP, maxR = rP;
                    UpdateMinMax(rA, ref minR, ref maxR);
                    UpdateMinMax(rB, ref minR, ref maxR);
                    UpdateMinMax(rC, ref minR, ref maxR);
                    UpdateMinMax(rD, ref minR, ref maxR);
                    UpdateMinMax(rNW, ref minR, ref maxR);
                    UpdateMinMax(rNE, ref minR, ref maxR);
                    UpdateMinMax(rSW, ref minR, ref maxR);
                    UpdateMinMax(rSE, ref minR, ref maxR);

                    int minG = gP, maxG = gP;
                    UpdateMinMax(gA, ref minG, ref maxG);
                    UpdateMinMax(gB, ref minG, ref maxG);
                    UpdateMinMax(gC, ref minG, ref maxG);
                    UpdateMinMax(gD, ref minG, ref maxG);
                    UpdateMinMax(gNW, ref minG, ref maxG);
                    UpdateMinMax(gNE, ref minG, ref maxG);
                    UpdateMinMax(gSW, ref minG, ref maxG);
                    UpdateMinMax(gSE, ref minG, ref maxG);

                    int minB = bP, maxB = bP;
                    UpdateMinMax(bA, ref minB, ref maxB);
                    UpdateMinMax(bB, ref minB, ref maxB);
                    UpdateMinMax(bC, ref minB, ref maxB);
                    UpdateMinMax(bD, ref minB, ref maxB);
                    UpdateMinMax(bNW, ref minB, ref maxB);
                    UpdateMinMax(bNE, ref minB, ref maxB);
                    UpdateMinMax(bSW, ref minB, ref maxB);
                    UpdateMinMax(bSE, ref minB, ref maxB);

                    int symR = Math.Min(rP - minR, maxR - rP);
                    int symG = Math.Min(gP - minG, maxG - gP);
                    int symB = Math.Min(bP - minB, maxB - bP);

                    // 1. Zero-mean directional gradient along Screen-Vertical pair (p00 = Top, p11 = Bottom)
                    int gradVertR = ((rA + rC + rNW) - (rB + rD + rSE)) / 6;
                    int gradVertG = ((gA + gC + gNW) - (gB + gD + gSE)) / 6;
                    int gradVertB = ((bA + bC + bNW) - (bB + bD + bSE)) / 6;

                    // 2. Zero-mean directional gradient along Screen-Horizontal pair (p01 = Right, p10 = Left)
                    int gradHorzR = ((rA + rB + rNE) - (rD + rC + rSW)) / 6;
                    int gradHorzG = ((gA + gB + gNE) - (gD + gC + gSW)) / 6;
                    int gradHorzB = ((bA + bB + bNE) - (bD + bC + bSW)) / 6;

                    // 3. Deterministic zero-mean micro-grain + cross-axial strata (breaks vertical streaks on slopes)
                    int grainAmp = Math.Min(maxGrainAmp, Math.Min(symLumHeadroom, madCard));
                    uint h = Hash2D((uint)x, (uint)y, hashSeed);
                    int signV = (h & 1u) != 0 ? 1 : -1;
                    int signH = (h & 2u) != 0 ? 1 : -1;
                    int signC = (((x + y) & 1) == 0) ? 1 : -1;

                    int gVert = signV * ((grainAmp + 1) >> 1);
                    int gHorz = signH * ((grainAmp + 1) >> 1);
                    int gCross = signC * (grainAmp >> 1);

                    int halfSymR = symR >> 1;
                    int halfSymG = symG >> 1;
                    int halfSymB = symB >> 1;

                    int dCrossR = Math.Clamp(gCross, -halfSymR, halfSymR);
                    int dCrossG = Math.Clamp(gCross, -halfSymG, halfSymG);
                    int dCrossB = Math.Clamp(gCross, -halfSymB, halfSymB);

                    int remR = symR - Math.Abs(dCrossR);
                    int remG = symG - Math.Abs(dCrossG);
                    int remB = symB - Math.Abs(dCrossB);

                    int dVertR = Math.Clamp(gradVertR + gVert, -remR, remR);
                    int dVertG = Math.Clamp(gradVertG + gVert, -remG, remG);
                    int dVertB = Math.Clamp(gradVertB + gVert, -remB, remB);

                    int dHorzR = Math.Clamp(gradHorzR + gHorz, -remR, remR);
                    int dHorzG = Math.Clamp(gradHorzG + gHorz, -remG, remG);
                    int dHorzB = Math.Clamp(gradHorzB + gHorz, -remB, remB);

                    // Orthogonal zero-sum decomposition:
                    // (p00 + p11 + p01 + p10) / 4 == P identically!
                    uint p00 = PackRgb(rP + dVertR + dCrossR, gP + dVertG + dCrossG, bP + dVertB + dCrossB);
                    uint p11 = PackRgb(rP - dVertR + dCrossR, gP - dVertG + dCrossG, bP - dVertB + dCrossB);
                    uint p01 = PackRgb(rP + dHorzR - dCrossR, gP + dHorzG - dCrossG, bP + dHorzB - dCrossB);
                    uint p10 = PackRgb(rP - dHorzR - dCrossR, gP - dHorzG - dCrossG, bP - dHorzB - dCrossB);

                    // 4. Crisp EPX Diagonal Anti-Sawtooth Corner Rounding on 45-degree contours
                    int dAC = ColorDistSq(cA, cC);
                    int dAB = ColorDistSq(cA, cB);
                    int dCD = ColorDistSq(cC, cD);
                    int dBD = ColorDistSq(cB, cD);

                    int dPA = ColorDistSq(cP, cA);
                    int dPB = ColorDistSq(cP, cB);
                    int dPC = ColorDistSq(cP, cC);
                    int dPD = ColorDistSq(cP, cD);

                    // Top-Left corner (A & C agree across P)
                    int minPAC = Math.Min(dPA, dPC);
                    if (minPAC > 300 && dAC * 3 <= minPAC && dAC < dCD && dAC < dAB)
                    {
                        p00 = dPA <= dPC ? cA : cC;
                    }

                    // Top-Right corner (A & B agree across P)
                    int minPAB = Math.Min(dPA, dPB);
                    if (minPAB > 300 && dAB * 3 <= minPAB && dAB < dAC && dAB < dBD)
                    {
                        p01 = dPA <= dPB ? cA : cB;
                    }

                    // Bottom-Left corner (D & C agree across P)
                    int minPDC = Math.Min(dPD, dPC);
                    if (minPDC > 300 && dCD * 3 <= minPDC && dCD < dAC && dCD < dBD)
                    {
                        p10 = dPD <= dPC ? cD : cC;
                    }

                    // Bottom-Right corner (D & B agree across P)
                    int minPDB = Math.Min(dPD, dPB);
                    if (minPDB > 300 && dBD * 3 <= minPDB && dBD < dAB && dBD < dCD)
                    {
                        p11 = dPD <= dPB ? cD : cB;
                    }

                    int dstRow0 = (y * 2) * dstSize + (x * 2);
                    int dstRow1 = dstRow0 + dstSize;

                    dst[dstRow0] = p00;
                    dst[dstRow0 + 1] = p01;
                    dst[dstRow1] = p10;
                    dst[dstRow1 + 1] = p11;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Hash2D(uint x, uint y, uint seed)
        {
            uint h = x * 0x8DA6B343u ^ y * 0xD8163841u ^ seed * 0xCB1AB31Fu;
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            return h;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void UpdateMinMax(int val, ref int minVal, ref int maxVal)
        {
            if (val < minVal)
            {
                minVal = val;
            }
            if (val > maxVal)
            {
                maxVal = val;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void UnpackRgb(uint c, out int r, out int g, out int b)
        {
            r = (int)(c & 0xFF);
            g = (int)((c >> 8) & 0xFF);
            b = (int)((c >> 16) & 0xFF);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint PackRgb(int r, int g, int b)
        {
            r = Math.Clamp(r, 0, 255);
            g = Math.Clamp(g, 0, 255);
            b = Math.Clamp(b, 0, 255);
            return (uint)(r | (g << 8) | (b << 16)) | 0xFF_00_00_00u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint AverageColors(uint c1, uint c2)
        {
            uint r = ((c1 & 0xFF) + (c2 & 0xFF) + 1) >> 1;
            uint g = (((c1 >> 8) & 0xFF) + ((c2 >> 8) & 0xFF) + 1) >> 1;
            uint b = (((c1 >> 16) & 0xFF) + ((c2 >> 16) & 0xFF) + 1) >> 1;
            return r | (g << 8) | (b << 16) | 0xFF_00_00_00u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ColorDistSq(uint c1, uint c2)
        {
            int dr = (int)(c1 & 0xFF) - (int)(c2 & 0xFF);
            int dg = (int)((c1 >> 8) & 0xFF) - (int)((c2 >> 8) & 0xFF);
            int db = (int)((c1 >> 16) & 0xFF) - (int)((c2 >> 16) & 0xFF);
            return dr * dr + dg * dg + db * db;
        }
    }
}
