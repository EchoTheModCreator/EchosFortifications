using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Random = System.Random;
using Pointer = UnityEngine.InputSystem.Pointer;

namespace Fortifications;

[BepInPlugin("com.fortifications.aoc", "Fortifications", "1.0.4")]
[BepInProcess("Ages of Conflict.exe")]
public sealed class Plugin : BaseUnityPlugin
{
	private enum ToolMode
	{
		View,
		Brush,
		Eraser,
		Border,
		Country
	}

	private enum PanelTab
	{
		Build,
		Overview,
		Economy,
		Balance,
		Settings
	}

	private sealed class FortData
	{
		public int Level;

		public int OwnerId;

		public int BaseHealth;

		public float Integrity = 1f;

		public FortData Clone()
		{
			return new FortData
			{
				Level = Level,
				OwnerId = OwnerId,
				BaseHealth = BaseHealth,
				Integrity = Integrity
			};
		}
	}

	private sealed class BatchStats
	{
		public int Changed;

		public int Spent;

		public int Refunded;

		public int Unaffordable;
	}

	private sealed class AiState
	{
		public float NextThink;

		public float WarSince = -1f;

		public float ReactDelay;

		public float ExecuteAt = -1f;

		public string Style = "";

		public int FocusId = -1;

		public List<int> PlanKeys;

		public List<int> PlanLevels;
	}

	private sealed class AiPlan
	{
		public readonly List<int> Keys = new List<int>();

		public readonly List<int> Levels = new List<int>();

		public readonly HashSet<LandTile> Used = new HashSet<LandTile>();

		public int Budget;

		public int MaxTiles;
	}

	private sealed class GameKit
	{
		public GameObject Hold;

		public Transform SliderRow;

		public Transform ToggleRow;

		public Transform SectionRow;

		public Transform TabToggle;

		public Transform Head;

		public Transform Scrollbar;

		public Sprite PanelSprite;

		public Color PanelColor = Color.white;

		public Sprite ButtonSprite;

		public Color ButtonColor = Color.white;

		public object Font;

		public Color TextColor = Color.white;

		public Color LightText = new Color(0.96f, 0.92f, 0.84f, 1f);

		public float RowH = 36f;

		public Canvas Canvas;

		public GameKit()
		{
		}
	}

	private sealed class NStat
	{
		public int Id;

		public int Count;

		public int Sum;

		public int Max;

		public double Maint;

		public string Name = "";

		public Color Col = Color.gray;

		public NStat()
		{
		}
	}

	private sealed class GeoBuf
	{
		public float[] X = new float[1024];

		public float[] Y = new float[1024];

		public byte[] R = new byte[1024];

		public byte[] G = new byte[1024];

		public byte[] B = new byte[1024];

		public byte[] A = new byte[1024];

		public int[] T = new int[3072];

		public int VCount;

		public int TCount;

		public void Clear()
		{
			VCount = 0;
			TCount = 0;
		}

		public int Vertex(float x, float y, float r, float g, float b, float a)
		{
			if (VCount == X.Length)
			{
				int newSize = VCount * 2;
				Array.Resize(ref X, newSize);
				Array.Resize(ref Y, newSize);
				Array.Resize(ref R, newSize);
				Array.Resize(ref G, newSize);
				Array.Resize(ref B, newSize);
				Array.Resize(ref A, newSize);
			}
			X[VCount] = x;
			Y[VCount] = y;
			R[VCount] = ToByte(r);
			G[VCount] = ToByte(g);
			B[VCount] = ToByte(b);
			A[VCount] = ToByte(a);
			return VCount++;
		}

		public void Triangle(int a, int b, int c)
		{
			if (TCount + 3 > T.Length)
			{
				Array.Resize(ref T, T.Length * 2);
			}
			T[TCount++] = a;
			T[TCount++] = b;
			T[TCount++] = c;
		}

		public void Append(GeoBuf other)
		{
			int vCount = VCount;
			int num = VCount + other.VCount;
			if (num > X.Length)
			{
				int num2;
				for (num2 = X.Length; num2 < num; num2 *= 2)
				{
				}
				Array.Resize(ref X, num2);
				Array.Resize(ref Y, num2);
				Array.Resize(ref R, num2);
				Array.Resize(ref G, num2);
				Array.Resize(ref B, num2);
				Array.Resize(ref A, num2);
			}
			Array.Copy(other.X, 0, X, vCount, other.VCount);
			Array.Copy(other.Y, 0, Y, vCount, other.VCount);
			Array.Copy(other.R, 0, R, vCount, other.VCount);
			Array.Copy(other.G, 0, G, vCount, other.VCount);
			Array.Copy(other.B, 0, B, vCount, other.VCount);
			Array.Copy(other.A, 0, A, vCount, other.VCount);
			VCount = num;
			while (TCount + other.TCount > T.Length)
			{
				Array.Resize(ref T, T.Length * 2);
			}
			for (int i = 0; i < other.TCount; i++)
			{
				T[TCount + i] = other.T[i] + vCount;
			}
			TCount += other.TCount;
		}

		private static byte ToByte(float v)
		{
			if (v <= 0f)
			{
				return 0;
			}
			if (v >= 1f)
			{
				return byte.MaxValue;
			}
			return (byte)(v * 255f + 0.5f);
		}
	}

	private sealed class OverlayJob
	{
		private enum StrokeKind
		{
			Glow,
			Casing,
			Core,
			Rail,
			Ring
		}

		public readonly int W;

		public readonly int H;

		public readonly int SS;

		public readonly int TW;

		public readonly int TH;

		public readonly byte[] Lv;

		public readonly float[] Integ;

		public bool Wear;

		public readonly float[] Sdf;

		public readonly float[] Lvf;

		public readonly float[] Intf;

		public readonly Color32[] Px;

		public readonly int[] Active;

		public int ActiveCount;

		public readonly GeoBuf Glow = new GeoBuf();

		public readonly GeoBuf Wall = new GeoBuf();

		public volatile bool Done;

		public volatile bool Failed;

		public string Error = "";

		private readonly float[] _dA;

		private readonly float[] _dB;

		private readonly int[] _ni;

		private readonly float[] _kernel;

		private readonly int _kr;

		private readonly float[] _patch;

		private readonly float[] _tmp;

		private int _bx0;

		private int _bx1;

		private int _by0;

		private int _by1;

		private static readonly float[] RampR;

		private static readonly float[] RampG;

		private static readonly float[] RampB;

		private readonly int[] _edgePt;

		private readonly List<int> _usedEdges = new List<int>();

		private readonly List<float> _ptX = new List<float>();

		private readonly List<float> _ptY = new List<float>();

		private readonly List<int> _nb0 = new List<int>();

		private readonly List<int> _nb1 = new List<int>();

		static OverlayJob()
		{
			RampR = new float[11];
			RampG = new float[11];
			RampB = new float[11];
			for (int i = 0; i <= 10; i++)
			{
				RampR[i] = (float)(int)LevelRamp[i].r / 255f;
				RampG[i] = (float)(int)LevelRamp[i].g / 255f;
				RampB[i] = (float)(int)LevelRamp[i].b / 255f;
			}
		}

		public OverlayJob(int w, int h, int ss)
		{
			W = w;
			H = h;
			SS = ss;
			TW = w * ss;
			TH = h * ss;
			int num = w * h;
			Lv = new byte[num];
			Integ = new float[num];
			Sdf = new float[num];
			Lvf = new float[num];
			Intf = new float[num];
			_dA = new float[num];
			_dB = new float[num];
			_ni = new int[num];
			Active = new int[num];
			Px = new Color32[TW * TH];
			_edgePt = new int[2 * (w + 2) * (h + 2)];
			for (int i = 0; i < _edgePt.Length; i++)
			{
				_edgePt[i] = -1;
			}
			int num2 = 2 * (int)Math.Round(0.18 * (double)ss * (double)ss);
			if (num2 < 2)
			{
				num2 = 2;
			}
			_kr = num2 / 2;
			_kernel = new float[num2 + 1];
			double num3 = 1.0;
			double num4 = 0.0;
			for (int j = 0; j <= num2; j++)
			{
				_kernel[j] = (float)num3;
				num4 += num3;
				num3 = num3 * (double)(num2 - j) / (double)(j + 1);
			}
			for (int k = 0; k <= num2; k++)
			{
				_kernel[k] = (float)((double)_kernel[k] / num4);
			}
			int num5 = ss + 2 * _kr;
			_patch = new float[num5 * num5];
			_tmp = new float[num5 * ss];
		}

		public void Run()
		{
			try
			{
				ComputeFields();
				Array.Clear(Px, 0, Px.Length);
				for (int i = 0; i < ActiveCount; i++)
				{
					int num = Active[i];
					ShadeTile(num % W, num / W, 0f);
				}
				BuildVectors();
			}
			catch (Exception ex)
			{
				Failed = true;
				Error = ex.ToString();
			}
			Done = true;
		}

		private void ComputeFields()
		{
			int w = W;
			int h = H;
			int num = w * h;
			for (int i = 0; i < num; i++)
			{
				Sdf[i] = -3f;
				Lvf[i] = 0f;
				Intf[i] = 1f;
			}
			ActiveCount = 0;
			int num2 = w;
			int num3 = -1;
			int num4 = h;
			int num5 = -1;
			for (int j = 0; j < h; j++)
			{
				for (int k = 0; k < w; k++)
				{
					if (Lv[j * w + k] != 0)
					{
						if (k < num2)
						{
							num2 = k;
						}
						if (k > num3)
						{
							num3 = k;
						}
						if (j < num4)
						{
							num4 = j;
						}
						if (j > num5)
						{
							num5 = j;
						}
					}
				}
			}
			_bx0 = num2;
			_bx1 = num3;
			_by0 = num4;
			_by1 = num5;
			if (num3 < 0)
			{
				return;
			}
			int num6 = Math.Max(0, num2 - 1);
			int num7 = Math.Min(w - 1, num3 + 1);
			int num8 = Math.Max(0, num4 - 1);
			int num9 = Math.Min(h - 1, num5 + 1);
			for (int l = num8; l <= num9; l++)
			{
				for (int m = num6; m <= num7; m++)
				{
					int num10 = l * w + m;
					if (Lv[num10] > 0)
					{
						_dA[num10] = ((m == 0 || l == 0 || m == w - 1 || l == h - 1) ? 1f : 1000000f);
					}
					else
					{
						_dA[num10] = 0f;
					}
				}
			}
			for (int n = num8; n <= num9; n++)
			{
				for (int num11 = num6; num11 <= num7; num11++)
				{
					int num12 = n * w + num11;
					float num13 = _dA[num12];
					if (num13 <= 0f)
					{
						continue;
					}
					if (num11 > num6)
					{
						num13 = Math.Min(num13, _dA[num12 - 1] + 1f);
					}
					if (n > num8)
					{
						num13 = Math.Min(num13, _dA[num12 - w] + 1f);
						if (num11 > num6)
						{
							num13 = Math.Min(num13, _dA[num12 - w - 1] + 1.4142f);
						}
						if (num11 < num7)
						{
							num13 = Math.Min(num13, _dA[num12 - w + 1] + 1.4142f);
						}
					}
					_dA[num12] = num13;
				}
			}
			for (int num14 = num9; num14 >= num8; num14--)
			{
				for (int num15 = num7; num15 >= num6; num15--)
				{
					int num16 = num14 * w + num15;
					float num17 = _dA[num16];
					if (!(num17 <= 0f))
					{
						if (num15 < num7)
						{
							num17 = Math.Min(num17, _dA[num16 + 1] + 1f);
						}
						if (num14 < num9)
						{
							num17 = Math.Min(num17, _dA[num16 + w] + 1f);
							if (num15 < num7)
							{
								num17 = Math.Min(num17, _dA[num16 + w + 1] + 1.4142f);
							}
							if (num15 > num6)
							{
								num17 = Math.Min(num17, _dA[num16 + w - 1] + 1.4142f);
							}
						}
						_dA[num16] = num17;
					}
				}
			}
			int num18 = Math.Max(0, num2 - 3);
			int num19 = Math.Min(w - 1, num3 + 3);
			int num20 = Math.Max(0, num4 - 3);
			int num21 = Math.Min(h - 1, num5 + 3);
			for (int num22 = num20; num22 <= num21; num22++)
			{
				for (int num23 = num18; num23 <= num19; num23++)
				{
					int num24 = num22 * w + num23;
					if (Lv[num24] > 0)
					{
						_dB[num24] = 0f;
						_ni[num24] = num24;
					}
					else
					{
						_dB[num24] = 1000000f;
						_ni[num24] = -1;
					}
				}
			}
			for (int num25 = num20; num25 <= num21; num25++)
			{
				for (int num26 = num18; num26 <= num19; num26++)
				{
					int num27 = num25 * w + num26;
					if (_dB[num27] <= 0f)
					{
						continue;
					}
					if (num26 > num18)
					{
						Relax(num27, num27 - 1, 1f);
					}
					if (num25 > num20)
					{
						Relax(num27, num27 - w, 1f);
						if (num26 > num18)
						{
							Relax(num27, num27 - w - 1, 1.4142f);
						}
						if (num26 < num19)
						{
							Relax(num27, num27 - w + 1, 1.4142f);
						}
					}
				}
			}
			for (int num28 = num21; num28 >= num20; num28--)
			{
				for (int num29 = num19; num29 >= num18; num29--)
				{
					int num30 = num28 * w + num29;
					if (!(_dB[num30] <= 0f))
					{
						if (num29 < num19)
						{
							Relax(num30, num30 + 1, 1f);
						}
						if (num28 < num21)
						{
							Relax(num30, num30 + w, 1f);
							if (num29 < num19)
							{
								Relax(num30, num30 + w + 1, 1.4142f);
							}
							if (num29 > num18)
							{
								Relax(num30, num30 + w - 1, 1.4142f);
							}
						}
					}
				}
			}
			for (int num31 = num20; num31 <= num21; num31++)
			{
				for (int num32 = num18; num32 <= num19; num32++)
				{
					int num33 = num31 * w + num32;
					if (Lv[num33] > 0)
					{
						Sdf[num33] = _dA[num33] - 0.5f;
						Lvf[num33] = (int)Lv[num33];
						Intf[num33] = (Wear ? Integ[num33] : 1f);
						Active[ActiveCount++] = num33;
					}
					else if (_dB[num33] < 100000f && _ni[num33] >= 0)
					{
						Sdf[num33] = Math.Max(-3f, 0f - (_dB[num33] - 0.5f));
						Lvf[num33] = (int)Lv[_ni[num33]];
						Intf[num33] = (Wear ? Integ[_ni[num33]] : 1f);
						if (_dB[num33] <= 1.7f)
						{
							Active[ActiveCount++] = num33;
						}
					}
				}
			}
		}

		private void Relax(int i, int j, float step)
		{
			float num = _dB[j] + step;
			if (num < _dB[i])
			{
				_dB[i] = num;
				_ni[i] = _ni[j];
			}
		}

		private static float Bilin(float[] arr, int w, int h, float u, float v)
		{
			if (u < 0f)
			{
				u = 0f;
			}
			if (v < 0f)
			{
				v = 0f;
			}
			if (u > (float)(w - 1))
			{
				u = w - 1;
			}
			if (v > (float)(h - 1))
			{
				v = h - 1;
			}
			int num = (int)u;
			int num2 = (int)v;
			int num3 = ((num + 1 < w) ? (num + 1) : num);
			int num4 = ((num2 + 1 < h) ? (num2 + 1) : num2);
			float num5 = u - (float)num;
			float num6 = v - (float)num2;
			float num7 = arr[num2 * w + num] * (1f - num5) + arr[num2 * w + num3] * num5;
			float num8 = arr[num4 * w + num] * (1f - num5) + arr[num4 * w + num3] * num5;
			return num7 * (1f - num6) + num8 * num6;
		}

		private static float Sm(float a, float b, float x)
		{
			float num = (x - a) / (b - a);
			if (num < 0f)
			{
				num = 0f;
			}
			if (num > 1f)
			{
				num = 1f;
			}
			return num * num * (3f - 2f * num);
		}

		private static float Hash01(float n)
		{
			float num = (float)Math.Sin((double)n * 12.9898) * 43758.547f;
			return num - (float)Math.Floor(num);
		}

		private static void Ramp(float L, out float r, out float g, out float b)
		{
			int num = (int)Math.Floor(L);
			if (num < 0)
			{
				num = 0;
			}
			if (num > 10)
			{
				num = 10;
			}
			int num2 = ((num + 1 > 10) ? 10 : (num + 1));
			float num3 = L - (float)num;
			if (num3 < 0f)
			{
				num3 = 0f;
			}
			if (num3 > 1f)
			{
				num3 = 1f;
			}
			r = RampR[num] + (RampR[num2] - RampR[num]) * num3;
			g = RampG[num] + (RampG[num2] - RampG[num]) * num3;
			b = RampB[num] + (RampB[num2] - RampB[num]) * num3;
		}

		public void ShadeTile(int tx, int ty, float flash)
		{
			int sS = SS;
			int kr = _kr;
			int num = sS + 2 * kr;
			int num2 = tx * sS;
			int num3 = ty * sS;
			for (int i = 0; i < num; i++)
			{
				float v = ((float)(num3 - kr + i) + 0.5f) / (float)sS - 0.5f;
				for (int j = 0; j < num; j++)
				{
					float u = ((float)(num2 - kr + j) + 0.5f) / (float)sS - 0.5f;
					_patch[i * num + j] = Bilin(Sdf, W, H, u, v);
				}
			}
			for (int k = 0; k < num; k++)
			{
				for (int l = 0; l < sS; l++)
				{
					float num4 = 0f;
					for (int m = 0; m <= 2 * kr; m++)
					{
						num4 += _kernel[m] * _patch[k * num + l + m];
					}
					_tmp[k * sS + l] = num4;
				}
			}
			for (int n = 0; n < sS; n++)
			{
				int num5 = num3 + n;
				float v2 = ((float)num5 + 0.5f) / (float)sS - 0.5f;
				for (int num6 = 0; num6 < sS; num6++)
				{
					int num7 = num2 + num6;
					float num8 = 0f;
					for (int num9 = 0; num9 <= 2 * kr; num9++)
					{
						num8 += _kernel[num9] * _tmp[(n + num9) * sS + num6];
					}
					if (num8 < -1.2f)
					{
						Px[num5 * TW + num7] = new Color32((byte)0, (byte)0, (byte)0, (byte)0);
						continue;
					}
					float u2 = ((float)num7 + 0.5f) / (float)sS - 0.5f;
					float l2 = Bilin(Lvf, W, H, u2, v2);
					float damage = (Wear ? (1f - Bilin(Intf, W, H, u2, v2)) : 0f);
					PaintTexel(num7, num5, num8, l2, damage, flash);
				}
			}
		}

		private static void Over(ref float r, ref float g, ref float b, ref float a, float cr, float cg, float cb, float ca)
		{
			if (!(ca <= 0f))
			{
				float num = ca + a * (1f - ca);
				float num2 = ((num > 1E-06f) ? (1f / num) : 0f);
				float num3 = a * (1f - ca);
				r = (cr * ca + r * num3) * num2;
				g = (cg * ca + g * num3) * num2;
				b = (cb * ca + b * num3) * num2;
				a = num;
			}
		}

		private static byte ToByte(float v)
		{
			if (v <= 0f)
			{
				return 0;
			}
			if (v >= 1f)
			{
				return byte.MaxValue;
			}
			return (byte)(v * 255f + 0.5f);
		}

		private void PaintTexel(int X, int Y, float S, float L, float damage, float flash)
		{
			int sS = SS;
			float num = 0.75f / (float)sS;
			Ramp(L, out var r, out var g, out var b);
			if (damage > 0f)
			{
				float num2 = damage * 0.55f;
				r += (0.5f - r) * num2;
				g += (0.22f - g) * num2;
				b += (0.14f - b) * num2;
			}
			float cr = r + (1f - r) * 0.45f;
			float cg = g + (1f - g) * 0.45f;
			float cb = b + (1f - b) * 0.45f;
			float num3 = (L - 1f) / 9f;
			if (num3 < 0f)
			{
				num3 = 0f;
			}
			if (num3 > 1f)
			{
				num3 = 1f;
			}
			float r2 = 0f;
			float g2 = 0f;
			float b2 = 0f;
			float a = 0f;
			if (S < 0f)
			{
				float ca = 0.4f * (1f - Sm(0f, 0.34f, 0f - S));
				Over(ref r2, ref g2, ref b2, ref a, 0f, 0f, 0f, ca);
				float num4 = 1f - (0f - S) / 1.05f;
				if (num4 > 0f)
				{
					num4 = (float)Math.Pow(num4, 1.9);
					float num5 = (L - 7.5f) / 2.5f;
					if (num5 < 0f)
					{
						num5 = 0f;
					}
					if (num5 > 1f)
					{
						num5 = 1f;
					}
					num5 *= 0.45f;
					Over(ref r2, ref g2, ref b2, ref a, r + (1f - r) * num5, g + (1f - g) * num5, b + (1f - b) * num5, num4 * (0.62f + 0.3f * num3) * (1f - 0.45f * damage));
				}
			}
			float num6 = Sm(0f - num, num, S);
			if (num6 > 0f)
			{
				Over(ref r2, ref g2, ref b2, ref a, r * 0.55f, g * 0.55f, b * 0.55f, num6 * (0.5f + 0.18f * num3) * (1f - 0.35f * damage));
				float num7 = (float)Math.Exp((0f - Math.Max(S, 0f)) * 2.4f) * num6;
				Over(ref r2, ref g2, ref b2, ref a, cr, cg, cb, num7 * 0.5f * (1f - 0.5f * damage));
				float num8 = num6 * Sm(0.3f, 0.7f, S) * (0.15f + 0.13f * num3);
				float num9 = (float)sS * 1.1f;
				float num10;
				if (L < 3.5f)
				{
					float x = (float)(X + Y) / num9 % 1f;
					num10 = Sm(0f, 0.1f, x) * (1f - Sm(0.36f, 0.46f, x));
				}
				else if (L < 6.5f)
				{
					float x2 = (float)(X + Y) / num9 % 1f;
					float x3 = (float)(X - Y + 4096) / num9 % 1f;
					float val = Sm(0f, 0.1f, x2) * (1f - Sm(0.3f, 0.38f, x2));
					float val2 = Sm(0f, 0.1f, x3) * (1f - Sm(0.3f, 0.38f, x3));
					num10 = Math.Max(val, val2);
				}
				else
				{
					float num11 = (float)X % num9 / num9 - 0.5f;
					float num12 = (float)Y % num9 / num9 - 0.5f;
					float x4 = (float)Math.Sqrt(num11 * num11 + num12 * num12);
					num10 = 1f - Sm(0.15f, 0.24f, x4);
					if (L >= 8.5f)
					{
						float x5 = (float)(X + Y) / num9 % 1f;
						num10 = Math.Max(num10, 0.6f * Sm(0f, 0.1f, x5) * (1f - Sm(0.3f, 0.38f, x5)));
					}
					num8 *= 1.25f;
				}
				if (num10 * num8 > 0.002f)
				{
					Over(ref r2, ref g2, ref b2, ref a, cr, cg, cb, num10 * num8);
				}
				if (damage > 0.12f)
				{
					float num13 = ((float)X * 0.71f + (float)Y * 0.37f) / ((float)sS * 0.65f) + 0.35f * (float)Math.Sin(((float)X - (float)Y * 0.6f) / ((float)sS * 0.35f));
					float num14 = (float)Math.Floor(num13);
					float x6 = Math.Abs(num13 - num14 - 0.5f);
					float num15 = 1f - Sm(0.012f, 0.055f, x6);
					if (num15 > 0f && Hash01(num14 + 3.7f) < damage * 1.3f)
					{
						Over(ref r2, ref g2, ref b2, ref a, 0.05f, 0.03f, 0.02f, num15 * 0.75f * num6);
					}
				}
			}
			if (flash > 0f && a > 0.01f)
			{
				float num16 = flash * Math.Min(1f, num6 + ((S < 0f) ? 0.4f : 0f));
				r2 += (1f - r2) * num16;
				g2 += (1f - g2) * num16;
				b2 += (1f - b2) * num16;
				a = Math.Max(a, num16 * 0.9f);
			}
			Px[Y * TW + X] = new Color32(ToByte(r2), ToByte(g2), ToByte(b2), ToByte(a));
		}

		private void BuildVectors()
		{
			Glow.Clear();
			Wall.Clear();
			if (_bx1 < 0)
			{
				return;
			}
			int num = 0;
			for (int i = _by0; i <= _by1; i++)
			{
				for (int j = _bx0; j <= _bx1; j++)
				{
					if (Lv[i * W + j] > num)
					{
						num = Lv[i * W + j];
					}
				}
			}
			GeoBuf geoBuf = new GeoBuf();
			GeoBuf geoBuf2 = new GeoBuf();
			GeoBuf geoBuf3 = new GeoBuf();
			GeoBuf geoBuf4 = new GeoBuf();
			GeoBuf geoBuf5 = new GeoBuf();
			GeoBuf geoBuf6 = new GeoBuf();
			float[] array = new float[4] { 0f, 0.72f, 1.44f, 2.16f };
			for (int k = 0; k < array.Length && (k <= 0 || num >= 3 * k + 1); k++)
			{
				List<float[]> list = ExtractLoops(array[k]);
				for (int l = 0; l < list.Count; l++)
				{
					float[] array2 = Chaikin(list[l], (list[l].Length >= 4000) ? 1 : 2);
					int num2 = array2.Length / 2;
					if (num2 >= 4)
					{
						float[] array3 = new float[num2];
						float[] array4 = new float[num2];
						float[] array5 = new float[num2];
						float num3 = 0f;
						for (int m = 0; m < num2; m++)
						{
							array3[m] = Bilin(Lvf, W, H, array2[2 * m], array2[2 * m + 1]);
							array4[m] = (Wear ? Bilin(Intf, W, H, array2[2 * m], array2[2 * m + 1]) : 1f);
							array5[m] = num3;
							int num4 = (m + 1) % num2;
							float num5 = array2[2 * num4] - array2[2 * m];
							float num6 = array2[2 * num4 + 1] - array2[2 * m + 1];
							num3 += (float)Math.Sqrt(num5 * num5 + num6 * num6);
						}
						if (k == 0)
						{
							Stroke(Glow, array2, array3, array4, array5, 0.55f, 0.6f, StrokeKind.Glow, 0);
							Stroke(geoBuf, array2, array3, array4, array5, 0.36f, 0.05f, StrokeKind.Casing, 0);
							Stroke(geoBuf2, array2, array3, array4, array5, 0.2f, 0.04f, StrokeKind.Core, 0);
							Stroke(geoBuf3, array2, array3, array4, array5, 0.05f, 0.03f, StrokeKind.Rail, 0);
							EmitTicks(geoBuf4, array2, array3, array4, array5, num3);
							EmitTowers(geoBuf6, array2, array3, array4, array5, num3);
						}
						else
						{
							Stroke(geoBuf5, array2, array3, array4, array5, 0.075f, 0.04f, StrokeKind.Ring, k);
						}
					}
				}
			}
			Wall.Append(geoBuf);
			Wall.Append(geoBuf2);
			Wall.Append(geoBuf3);
			Wall.Append(geoBuf4);
			Wall.Append(geoBuf5);
			Wall.Append(geoBuf6);
		}

		private float SAt(int x, int y)
		{
			if (x < 0 || y < 0 || x >= W || y >= H)
			{
				return -3f;
			}
			return Sdf[y * W + x];
		}

		private int EdgePoint(int x, int y, int e, float iso)
		{
			int num;
			int num2;
			int num3;
			int num4;
			int num5;
			switch (e)
			{
			case 0:
				num = x;
				num2 = y;
				num3 = x + 1;
				num4 = y;
				num5 = (y + 1) * (W + 2) + (x + 1) << 1;
				break;
			case 1:
				num = x + 1;
				num2 = y;
				num3 = x + 1;
				num4 = y + 1;
				num5 = ((y + 1) * (W + 2) + (x + 2) << 1) | 1;
				break;
			case 2:
				num = x;
				num2 = y + 1;
				num3 = x + 1;
				num4 = y + 1;
				num5 = (y + 2) * (W + 2) + (x + 1) << 1;
				break;
			default:
				num = x;
				num2 = y;
				num3 = x;
				num4 = y + 1;
				num5 = ((y + 1) * (W + 2) + (x + 1) << 1) | 1;
				break;
			}
			int num6 = _edgePt[num5];
			if (num6 >= 0)
			{
				return num6;
			}
			float num7 = SAt(num, num2);
			float num8 = SAt(num3, num4);
			float num9 = ((num8 != num7) ? ((iso - num7) / (num8 - num7)) : 0.5f);
			int count = _ptX.Count;
			_ptX.Add((float)num + (float)(num3 - num) * num9);
			_ptY.Add((float)num2 + (float)(num4 - num2) * num9);
			_nb0.Add(-1);
			_nb1.Add(-1);
			_edgePt[num5] = count;
			_usedEdges.Add(num5);
			return count;
		}

		private void Segment(int x, int y, int e1, int e2, float iso)
		{
			int num = EdgePoint(x, y, e1, iso);
			int num2 = EdgePoint(x, y, e2, iso);
			if (_nb0[num] < 0)
			{
				_nb0[num] = num2;
			}
			else
			{
				_nb1[num] = num2;
			}
			if (_nb0[num2] < 0)
			{
				_nb0[num2] = num;
			}
			else
			{
				_nb1[num2] = num;
			}
		}

		private List<float[]> ExtractLoops(float iso)
		{
			_ptX.Clear();
			_ptY.Clear();
			_nb0.Clear();
			_nb1.Clear();
			int num = Math.Max(-1, _bx0 - 4);
			int num2 = Math.Min(W - 1, _bx1 + 3);
			int num3 = Math.Max(-1, _by0 - 4);
			int num4 = Math.Min(H - 1, _by1 + 3);
			for (int i = num3; i <= num4; i++)
			{
				for (int j = num; j <= num2; j++)
				{
					float num5 = SAt(j, i);
					float num6 = SAt(j + 1, i);
					float num7 = SAt(j + 1, i + 1);
					float num8 = SAt(j, i + 1);
					int num9 = (int)(((num5 > iso) ? 1u : 0u) | (uint)((num6 > iso) ? 2 : 0) | (uint)((num7 > iso) ? 4 : 0)) | ((num8 > iso) ? 8 : 0);
					if (num9 == 0 || num9 == 15)
					{
						continue;
					}
					bool flag = (num5 + num6 + num7 + num8) * 0.25f > iso;
					switch (num9)
					{
					case 1:
						Segment(j, i, 3, 0, iso);
						break;
					case 2:
						Segment(j, i, 0, 1, iso);
						break;
					case 3:
						Segment(j, i, 3, 1, iso);
						break;
					case 4:
						Segment(j, i, 1, 2, iso);
						break;
					case 5:
						if (flag)
						{
							Segment(j, i, 2, 3, iso);
							Segment(j, i, 0, 1, iso);
						}
						else
						{
							Segment(j, i, 3, 0, iso);
							Segment(j, i, 1, 2, iso);
						}
						break;
					case 6:
						Segment(j, i, 0, 2, iso);
						break;
					case 7:
						Segment(j, i, 2, 3, iso);
						break;
					case 8:
						Segment(j, i, 2, 3, iso);
						break;
					case 9:
						Segment(j, i, 0, 2, iso);
						break;
					case 10:
						if (flag)
						{
							Segment(j, i, 3, 0, iso);
							Segment(j, i, 1, 2, iso);
						}
						else
						{
							Segment(j, i, 0, 1, iso);
							Segment(j, i, 2, 3, iso);
						}
						break;
					case 11:
						Segment(j, i, 1, 2, iso);
						break;
					case 12:
						Segment(j, i, 3, 1, iso);
						break;
					case 13:
						Segment(j, i, 0, 1, iso);
						break;
					case 14:
						Segment(j, i, 3, 0, iso);
						break;
					}
				}
			}
			for (int k = 0; k < _usedEdges.Count; k++)
			{
				_edgePt[_usedEdges[k]] = -1;
			}
			_usedEdges.Clear();
			List<float[]> list = new List<float[]>();
			int count = _ptX.Count;
			bool[] array = new bool[count];
			List<float> list2 = new List<float>();
			for (int l = 0; l < count; l++)
			{
				if (array[l])
				{
					continue;
				}
				list2.Clear();
				int num10 = -1;
				int num11 = l;
				while (true)
				{
					array[num11] = true;
					list2.Add(_ptX[num11]);
					list2.Add(_ptY[num11]);
					int num12 = -1;
					int num13 = _nb0[num11];
					int num14 = _nb1[num11];
					if (num13 >= 0 && num13 != num10 && !array[num13])
					{
						num12 = num13;
					}
					else if (num14 >= 0 && num14 != num10 && !array[num14])
					{
						num12 = num14;
					}
					if (num12 < 0)
					{
						break;
					}
					num10 = num11;
					num11 = num12;
				}
				if (list2.Count >= 8)
				{
					list.Add(list2.ToArray());
				}
			}
			return list;
		}

		private static float[] Chaikin(float[] p, int iterations)
		{
			for (int i = 0; i < iterations; i++)
			{
				int num = p.Length / 2;
				float[] array = new float[p.Length * 2];
				for (int j = 0; j < num; j++)
				{
					int num2 = (j + 1) % num;
					float num3 = p[2 * j];
					float num4 = p[2 * j + 1];
					float num5 = p[2 * num2];
					float num6 = p[2 * num2 + 1];
					array[4 * j] = 0.75f * num3 + 0.25f * num5;
					array[4 * j + 1] = 0.75f * num4 + 0.25f * num6;
					array[4 * j + 2] = 0.25f * num3 + 0.75f * num5;
					array[4 * j + 3] = 0.25f * num4 + 0.75f * num6;
				}
				p = array;
			}
			return p;
		}

		private static void Direction(float ax, float ay, float bx, float by, out float dx, out float dy)
		{
			dx = bx - ax;
			dy = by - ay;
			float num = (float)Math.Sqrt(dx * dx + dy * dy);
			if (num < 1E-06f)
			{
				dx = 1f;
				dy = 0f;
			}
			else
			{
				dx /= num;
				dy /= num;
			}
		}

		private static float WidthMul(StrokeKind kind, float L)
		{
			if (L < 1f)
			{
				L = 1f;
			}
			if (L > 10f)
			{
				L = 10f;
			}
			return kind switch
			{
				StrokeKind.Glow => 0.7f + 0.07f * L, 
				StrokeKind.Casing => 0.75f + 0.05f * L, 
				StrokeKind.Core => 0.75f + 0.05f * L, 
				_ => 1f, 
			};
		}

		private static float DashFactor(float L, float s)
		{
			float num = 2.7f - L;
			if (num <= 0f)
			{
				return 1f;
			}
			if (num > 1f)
			{
				num = 1f;
			}
			float x = s / 0.8f % 1f;
			float num2 = Sm(0f, 0.08f, x) * (1f - Sm(0.55f, 0.65f, x));
			return 1f - num * (1f - (0.08f + 0.92f * num2));
		}

		private void StrokeColor(StrokeKind kind, float L, float ig, float s, int ringK, out float r, out float g, out float b, out float a)
		{
			Ramp(L, out var r2, out var g2, out var b2);
			float num = r2 + (1f - r2) * 0.45f;
			float num2 = g2 + (1f - g2) * 0.45f;
			float num3 = b2 + (1f - b2) * 0.45f;
			float num4 = (Wear ? (1f - ig) : 0f);
			if (num4 < 0f)
			{
				num4 = 0f;
			}
			if (num4 > 1f)
			{
				num4 = 1f;
			}
			switch (kind)
			{
			case StrokeKind.Glow:
			{
				float num12 = (L - 7.5f) / 2.5f;
				if (num12 < 0f)
				{
					num12 = 0f;
				}
				if (num12 > 1f)
				{
					num12 = 1f;
				}
				num12 *= 0.45f;
				r = r2 + (1f - r2) * num12;
				g = g2 + (1f - g2) * num12;
				b = b2 + (1f - b2) * num12;
				a = 0.3f * (1f - 0.5f * num4);
				break;
			}
			case StrokeKind.Casing:
			{
				float num6 = ((Hash01((float)Math.Floor(s * 1.6f) + 7f) < num4 * 0.95f) ? 0.35f : 1f);
				r = r2 * 0.3f;
				g = g2 * 0.3f;
				b = b2 * 0.3f;
				a = 0.7f * num6 * DashFactor(L, s);
				break;
			}
			case StrokeKind.Core:
			{
				float num9 = ((Hash01((float)Math.Floor(s * 1.6f) + 7f) < num4 * 0.95f) ? 0.12f : 1f);
				float num10 = num4 * 0.6f;
				r = num * (1f - num10) + 0.5f * num10;
				g = num2 * (1f - num10) + 0.16f * num10;
				b = num3 * (1f - num10) + 0.1f * num10;
				float num11 = (L - 8f) / 2f;
				if (num11 < 0f)
				{
					num11 = 0f;
				}
				if (num11 > 1f)
				{
					num11 = 1f;
				}
				num11 *= 0.6f * (1f - num4);
				r += (1f - r) * num11;
				g += (0.88f - g) * num11;
				b += (0.5f - b) * num11;
				a = 0.98f * num9 * DashFactor(L, s);
				break;
			}
			case StrokeKind.Rail:
			{
				float num7 = Hash01((float)Math.Floor(s * 1.6f) + 7f);
				float num8 = L - 4.2f;
				if (num8 < 0f)
				{
					num8 = 0f;
				}
				if (num8 > 1f)
				{
					num8 = 1f;
				}
				r = 0.08f;
				g = 0.05f;
				b = 0.04f;
				a = 0.65f * num8 * ((num7 < num4 * 0.95f) ? 0.2f : 1f);
				break;
			}
			default:
			{
				float num5 = L - 3f * (float)ringK;
				if (num5 < 0f)
				{
					num5 = 0f;
				}
				if (num5 > 1f)
				{
					num5 = 1f;
				}
				r = num;
				g = num2;
				b = num3;
				a = 0.65f * num5 * (0.6f + 0.4f * (1f - num4));
				break;
			}
			}
		}

		private void Stroke(GeoBuf g, float[] p, float[] L, float[] ig, float[] arc, float width, float feather, StrokeKind kind, int ringK)
		{
			int num = p.Length / 2;
			if (num < 3)
			{
				return;
			}
			float num2 = width * 0.5f;
			int vCount = g.VCount;
			for (int i = 0; i < num; i++)
			{
				int num3 = (i + num - 1) % num;
				int num4 = (i + 1) % num;
				Direction(p[2 * num3], p[2 * num3 + 1], p[2 * i], p[2 * i + 1], out var dx, out var dy);
				Direction(p[2 * i], p[2 * i + 1], p[2 * num4], p[2 * num4 + 1], out var dx2, out var dy2);
				float num5 = 0f - dy;
				float num6 = dx;
				float num7 = 0f - dy2;
				float num8 = dx2;
				float num9 = num5 + num7;
				float num10 = num6 + num8;
				float num11 = (float)Math.Sqrt(num9 * num9 + num10 * num10);
				if (num11 < 0.0001f)
				{
					num9 = num5;
					num10 = num6;
					num11 = 1f;
				}
				num9 /= num11;
				num10 /= num11;
				float val = num9 * num5 + num10 * num6;
				float num12 = 1f / Math.Max(0.5f, val);
				if (num12 > 2f)
				{
					num12 = 2f;
				}
				StrokeColor(kind, L[i], ig[i], arc[i], ringK, out var r, out var g2, out var b, out var a);
				float num13 = num2 * WidthMul(kind, L[i]);
				float num14 = num13 * num12;
				float num15 = (num13 + feather) * num12;
				float num16 = p[2 * i] + 0.5f;
				float num17 = p[2 * i + 1] + 0.5f;
				g.Vertex(num16 - num9 * num15, num17 - num10 * num15, r, g2, b, 0f);
				g.Vertex(num16 - num9 * num14, num17 - num10 * num14, r, g2, b, a);
				g.Vertex(num16 + num9 * num14, num17 + num10 * num14, r, g2, b, a);
				g.Vertex(num16 + num9 * num15, num17 + num10 * num15, r, g2, b, 0f);
			}
			for (int j = 0; j < num; j++)
			{
				int num18 = (j + 1) % num;
				for (int k = 0; k < 3; k++)
				{
					int num19 = vCount + j * 4 + k;
					int b2 = num19 + 1;
					int num20 = vCount + num18 * 4 + k;
					int num21 = num20 + 1;
					g.Triangle(num19, b2, num21);
					g.Triangle(num19, num21, num20);
				}
			}
		}

		private static void Poly(GeoBuf g, float cx, float cy, float radius, int sides, double rotation, float r, float gr, float b, float a)
		{
			int a2 = g.Vertex(cx, cy, r, gr, b, a);
			int vCount = g.VCount;
			for (int i = 0; i < sides; i++)
			{
				double num = rotation + (double)i * 2.0 * Math.PI / (double)sides;
				g.Vertex(cx + (float)Math.Cos(num) * radius, cy + (float)Math.Sin(num) * radius, r, gr, b, a);
			}
			for (int j = 0; j < sides; j++)
			{
				g.Triangle(a2, vCount + j, vCount + (j + 1) % sides);
			}
		}

		private static void Star(GeoBuf g, float cx, float cy, float outer, float inner, int points, float r, float gr, float b, float a)
		{
			int a2 = g.Vertex(cx, cy, r, gr, b, a);
			int vCount = g.VCount;
			int num = points * 2;
			for (int i = 0; i < num; i++)
			{
				double num2 = Math.PI / 2.0 + (double)i * Math.PI / (double)points;
				float num3 = ((i % 2 == 0) ? outer : inner);
				g.Vertex(cx + (float)Math.Cos(num2) * num3, cy + (float)Math.Sin(num2) * num3, r, gr, b, a);
			}
			for (int j = 0; j < num; j++)
			{
				g.Triangle(a2, vCount + j, vCount + (j + 1) % num);
			}
		}

		private static void DrawTower(GeoBuf g, float x, float y, float level)
		{
			Ramp(level, out var r, out var g2, out var b);
			r += (1f - r) * 0.55f;
			g2 += (1f - g2) * 0.55f;
			b += (1f - b) * 0.55f;
			if (level < 5f)
			{
				Poly(g, x, y, 0.27f, 12, 0.0, 0.1f, 0.08f, 0.05f, 0.9f);
				Poly(g, x, y, 0.18f, 12, 0.0, 1f, 0.86f, 0.55f, 1f);
			}
			else if (level < 7f)
			{
				Poly(g, x, y, 0.36f, 4, Math.PI / 4.0, 0.1f, 0.08f, 0.05f, 0.92f);
				Poly(g, x, y, 0.25f, 4, Math.PI / 4.0, r, g2, b, 1f);
			}
			else if (level < 9f)
			{
				Poly(g, x, y, 0.4f, 6, 0.0, 0.1f, 0.08f, 0.05f, 0.94f);
				Poly(g, x, y, 0.3f, 6, 0.0, r, g2, b, 1f);
				Poly(g, x, y, 0.12f, 12, 0.0, 0.1f, 0.08f, 0.05f, 0.9f);
			}
			else
			{
				Star(g, x, y, 0.5f, 0.28f, 8, 0.1f, 0.08f, 0.05f, 0.95f);
				Star(g, x, y, 0.4f, 0.21f, 8, 1f, 0.88f, 0.5f, 1f);
				Poly(g, x, y, 0.11f, 12, 0.0, 1f, 1f, 0.92f, 1f);
			}
		}

		private void EmitTowers(GeoBuf g, float[] p, float[] L, float[] ig, float[] arc, float total)
		{
			int num = p.Length / 2;
			if (total < 2.5f)
			{
				return;
			}
			float num2 = 1f;
			int i = 0;
			float num7;
			for (; num2 < total; num2 += Math.Max(2.2f, 4.4f - 1.8f * num7))
			{
				for (; i < num - 1 && arc[i + 1] < num2; i++)
				{
				}
				int num3 = (i + 1) % num;
				float num4 = ((num3 == 0) ? (total - arc[i]) : (arc[num3] - arc[i]));
				float num5 = ((num4 > 1E-06f) ? ((num2 - arc[i]) / num4) : 0f);
				float x = p[2 * i] + (p[2 * num3] - p[2 * i]) * num5 + 0.5f;
				float y = p[2 * i + 1] + (p[2 * num3 + 1] - p[2 * i + 1]) * num5 + 0.5f;
				float num6 = L[i];
				if (num6 >= 3f && ig[i] > 0.35f)
				{
					DrawTower(g, x, y, num6);
				}
				num7 = (num6 - 3f) / 7f;
				if (num7 < 0f)
				{
					num7 = 0f;
				}
				if (num7 > 1f)
				{
					num7 = 1f;
				}
			}
		}

		private void EmitTicks(GeoBuf g, float[] p, float[] L, float[] ig, float[] arc, float total)
		{
			int num = p.Length / 2;
			float num2 = 0.2f;
			int i = 0;
			for (; num2 < total; num2 += 0.55f)
			{
				for (; i < num - 1 && arc[i + 1] < num2; i++)
				{
				}
				float num3 = L[i];
				if (num3 >= 6.5f && ig[i] > 0.5f)
				{
					int num4 = (i + 1) % num;
					float num5 = ((num4 == 0) ? (total - arc[i]) : (arc[num4] - arc[i]));
					float num6 = ((num5 > 1E-06f) ? ((num2 - arc[i]) / num5) : 0f);
					float num7 = p[2 * i] + (p[2 * num4] - p[2 * i]) * num6 + 0.5f;
					float num8 = p[2 * i + 1] + (p[2 * num4 + 1] - p[2 * i + 1]) * num6 + 0.5f;
					Direction(p[2 * i], p[2 * i + 1], p[2 * num4], p[2 * num4 + 1], out var dx, out var dy);
					float num9 = 0f - dy;
					float num10 = dx;
					Ramp(num3, out var r, out var g2, out var b);
					r += (1f - r) * 0.6f;
					g2 += (1f - g2) * 0.6f;
					b += (1f - b) * 0.6f;
					float a = Math.Min(1f, num3 - 6.5f) * 0.9f;
					int a2 = g.Vertex(num7 - num9 * 0.21f - dx * 0.05f, num8 - num10 * 0.21f - dy * 0.05f, r, g2, b, a);
					int b2 = g.Vertex(num7 + num9 * 0.21f - dx * 0.05f, num8 + num10 * 0.21f - dy * 0.05f, r, g2, b, a);
					int num11 = g.Vertex(num7 + num9 * 0.21f + dx * 0.05f, num8 + num10 * 0.21f + dy * 0.05f, r, g2, b, a);
					int c = g.Vertex(num7 - num9 * 0.21f + dx * 0.05f, num8 - num10 * 0.21f + dy * 0.05f, r, g2, b, a);
					g.Triangle(a2, b2, num11);
					g.Triangle(a2, num11, c);
				}
			}
		}
	}

	private const int MaxLevel = 10;

	private const int WindowId = 582114;

	private const int FileMagicV1 = 827609670;

	private const int FileMagicV2 = 844386886;

	private const float PanelWidth = 420f;

	private static readonly float[] LeakDefault;

	private static readonly float[] LeakLive;

	private static float _bonusPerLevel;

	private static bool _wearOn;

	private static bool _removeOnCapture;

	private static float _wearRate;

	private static readonly Color32[] LevelRamp;

	private static Plugin _instance;

	private readonly Dictionary<int, FortData> _forts = new Dictionary<int, FortData>();

	private SimpleGrid<LandTile> _grid;

	private int _gridW;

	private int _gridH;

	private bool _dirty;

	private long _repelled;

	private readonly Dictionary<int, float> _flash = new Dictionary<int, float>();

	private Dictionary<int, FortData> _undo;

	private int _undoRefund;

	private int _undoRefundId = -1;

	private float _validateAfter;

	private float _nextValidate;

	private ConfigEntry<Key> _cfgHotkey;

	private ConfigEntry<float> _cfgOpacity;

	private ConfigEntry<bool> _cfgPulse;

	private ConfigEntry<bool> _cfgFlash;

	private ConfigEntry<bool> _cfgTooltip;

	private ConfigEntry<float> _cfgScale;

	private ConfigEntry<bool> _cfgProtectPlans;

	private ConfigEntry<bool> _cfgCharge;

	private ConfigEntry<bool> _cfgMaint;

	private ConfigEntry<bool> _cfgAi;

	private ConfigEntry<float> _cfgCostScale;

	private ConfigEntry<bool> _cfgLegend;

	private ConfigEntry<float> _cfgBonus;

	private ConfigEntry<bool> _cfgWear;

	private ConfigEntry<float> _cfgWearRate;

	private ConfigEntry<float> _cfgAiRate;

	private ConfigEntry<float> _cfgAiLineRate;

	private ConfigEntry<int> _cfgAiMaxLevel;

	private ConfigEntry<float> _cfgBright;

	private ConfigEntry<bool> _cfgRefund;

	private ConfigEntry<float> _cfgRefundPct;

	private ConfigEntry<bool> _cfgRemoveOnCapture;

	private ConfigEntry<Key> _cfgMapKey;

	private ConfigEntry<bool> _cfgLevelNumbers;

	private ConfigEntry<bool> _cfgGameUi;

	private ConfigEntry<float> _cfgMenuSize;

	private readonly ConfigEntry<float>[] _cfgLeak = new ConfigEntry<float>[11];

	private string _dataDir;

	private Session _lastSession;

	private DataCollection _lastCollection;

	private string _bucket = "";

	private string _initialFilename = "";

	private bool _savedInSession;

	private bool _sessionEditor;

	private bool _saveNow;

	private bool _scenarioSavePending;

	private bool _needLoad;

	private string _loadPath = "";

	private static FieldInfo _healthField;

	private static MethodInfo _terrainHealthMethod;

	private static bool _terrainHealthResolved;

	private static MethodInfo _overUiMethod;

	private static bool _overUiResolved;

	private static readonly object RngLock;

	private static readonly Random Rng;

	private static Func<Camera, Vector3, Vector3> _tiltScreenAt;

	private static Func<Camera, Vector3, Vector3> _tiltMapOf;

	private bool _compatBound;

	private int _hotkeyFrame = -1;

	private object _plansEntry;

	private PropertyInfo _plansValue;

	private bool _plansLast;

	private bool _plansKnown;

	private int _plansTries;

	private float _plansNextTry;

	private static readonly int[] CostCum;

	private static float _costScaleLive;

	private static MethodInfo _incomeMethod;

	private static bool _incomeResolved;

	private int _lastMonthKey = int.MinValue;

	private float _nextMonthCheck;

	private readonly Dictionary<int, double> _maintCarry = new Dictionary<int, double>();

	private int _maintLastPaid;

	private int _maintLastDecayed;

	private const int AiReserveMin = 15;

	private readonly Dictionary<int, AiState> _ai = new Dictionary<int, AiState>();

	private int _aiCursor;

	private int _aiBuilt;

	private int _aiSpent;

	private int _aiPlans;

	private int _aiLogLeft = 12;

	private int _aiPlanFrame = -1;

	private GameKit _kit;

	private bool _gameUiOpen;

	private bool _gwKitErrorLogged;

	private GameObject _gwRoot;

	private RectTransform _gwRect;

	private Camera _gwCam;

	private Transform _gwContent;

	private ScrollRect _gwScroll;

	private CanvasGroup _gwGroup;

	private float _gwOpenTime;

	private float _gwRow = 36f;

	private GameObject _gwDying;

	private CanvasGroup _gwDyingGroup;

	private float _gwDyingStart;

	private float _gwW;

	private float _gwH;

	private bool _gwRebuild;

	private float _gwNextUpdate;

	private string _gwBuiltLang = "";

	private readonly List<Action> _gwUpdaters = new List<Action>();

	private static readonly PanelTab[] GwTabs;

	private static readonly string[] GwTabKeys;

	private static Type _tmpBase;

	private static Type _tmpUgui;

	private static bool _tmpReady;

	private static readonly Dictionary<string, PropertyInfo> TmpProps;

	private static readonly string[] LangCodes;

	private static readonly string[] LangLabels;

	private static readonly string[] LangShort;

	private static readonly Dictionary<string, string[]> Strings;

	private static int _lang;

	private static string _langApplied;

	private ConfigEntry<string> _cfgLang;

	private bool _panelOpen;

	private ToolMode _tool;

	private PanelTab _tab;

	private bool _mouseOverPanel;

	private bool _overlayDirty;

	private bool _waitingKey;

	private bool _waitingMapKey;

	private bool _mapOn;

	private Rect _panelRect;

	private bool _panelPlaced;

	private float _uiScale = 1f;

	private int _level = 3;

	private int _brushRadius = 2;

	private int _borderDepth = 3;

	private bool _borderOnlyEnemies;

	private bool _clearArmed;

	private float _clearArmedTime;

	private bool _stroking;

	private Dictionary<int, FortData> _stroke;

	private BatchStats _strokeStats;

	private int _strokeLevel;

	private int _strokeOwnerId = -1;

	private bool _estValid;

	private int _estCount;

	private int _estCost;

	private float _estNext;

	private int _hoverBrushTiles;

	private int _hoverBrushCost;

	private string _msg = "";

	private Color _msgColor = Color.white;

	private float _msgTime = -100f;

	private LandTile _hoverTile;

	private bool _hoverValid;

	private int _hoverX;

	private int _hoverY;

	private float _hoverPpt;

	private Vector2 _hoverCenter;

	private Vector2 _mouseGui;

	private GameObject _overlayGo;

	private Material _overlayMat;

	private Mesh _overlayMesh;

	private Texture2D _overlayTex;

	private OverlayJob _job;

	private GameObject _vecRoot;

	private Mesh _glowMesh;

	private Mesh _wallMesh;

	private Material _glowMat;

	private Material _wallMat;

	private bool _hasVectors;

	private bool _building;

	private float _nextBuildAllowed;

	private bool _jobErrorLogged;

	private int _overlayW;

	private int _overlayH;

	private int _ss = 1;

	private int _texW;

	private int _texH;

	private bool _useGuiOverlay;

	private float _overlayAlpha = 0.85f;

	private float _nextFlashStep;

	private readonly Dictionary<int, NStat> _statByNation = new Dictionary<int, NStat>();

	private readonly List<NStat> _statSorted = new List<NStat>();

	private readonly int[] _statLevels = new int[11];

	private int _statTotal;

	private double _statMaintTotal;

	private float _nextStats;

	private static readonly Color MsgOk;

	private static readonly Color MsgWarn;

	private static readonly Color MsgBad;

	private bool _stylesReady;

	private bool _guiErrorLogged;

	private Texture2D _tWindow;

	private Texture2D _tCard;

	private Texture2D _tBtn;

	private Texture2D _tBtnHover;

	private Texture2D _tBtnActive;

	private Texture2D _tGold;

	private Texture2D _tGoldHover;

	private Texture2D _tGoldActive;

	private Texture2D _tDanger;

	private Texture2D _tDangerHover;

	private Texture2D _tTabNormal;

	private Texture2D _tTabHover;

	private Texture2D _tTabSel;

	private Texture2D _tTip;

	private Texture2D _tSolid;

	private Texture2D _tThin;

	private Texture2D _tRing;

	private Texture2D _tDisc;

	private Texture2D _tFrame;

	private Texture2D _tGlow;

	private Texture2D _tDot;

	private Texture2D _tLegend;

	private GUIStyle _stWindow;

	private GUIStyle _stCard;

	private GUIStyle _stTitle;

	private GUIStyle _stSub;

	private GUIStyle _stText;

	private GUIStyle _stSection;

	private GUIStyle _stBtn;

	private GUIStyle _stBtnGold;

	private GUIStyle _stBtnDanger;

	private GUIStyle _stTab;

	private GUIStyle _stTabSel;

	private GUIStyle _stSolid;

	private GUIStyle _stThin;

	private GUIStyle _stChipText;

	private GUIStyle _stChipSmall;

	private GUIStyle _stTip;

	private GUIStyle _stLevelName;

	private GUIStyle _stBadgeText;

	private GUIStyle _stRowText;

	private GUIStyle _stRowTextRight;

	private GUIStyle _stGoldText;

	private GUIStyle _stLegend;

	private GUIStyle _stLevelNum;

	private static readonly Color Gold;

	private static readonly Color GoldLight;

	private static readonly Color GoldHover;

	private static readonly Color GoldDark;

	private static readonly Color TextMain;

	private static readonly Color TextMuted;

	private static readonly Color TextOnGold;

	private static readonly Color CardBase;

	private static readonly Color DangerRed;

	private static readonly float[][] BalancePresets;

	private static readonly string[] PresetKeys;

	private bool AiActive
	{
		get
		{
			if (_cfgAi != null && _cfgAi.Value && _cfgCharge.Value)
			{
				return _grid != null;
			}
			return false;
		}
	}

	private float AiRate => Mathf.Clamp(_cfgAiRate.Value, 0.25f, 4f);

	private void Awake()
	{
		_instance = this;
		_dataDir = Path.Combine(Paths.ConfigPath, "Fortifications");
		try
		{
			Directory.CreateDirectory(_dataDir);
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Cannot create data folder: " + ex.Message));
		}
		_cfgHotkey = ((BaseUnityPlugin)this).Config.Bind<Key>("General", "Hotkey", (Key)30, "Key that shows or hides the fortification map and panel.");
		_cfgOpacity = ((BaseUnityPlugin)this).Config.Bind<float>("Display", "OverlayOpacity", 0.85f, "Opacity of the fortification layer on the map (0.2 - 1).");
		_cfgPulse = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "Pulse", true, "Gently pulse the fortification layer.");
		_cfgFlash = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "AttackFlash", true, "Flash fortified tiles when they repel an attack.");
		_cfgTooltip = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "Tooltip", true, "Show a tooltip with fortification details under the cursor.");
		_cfgScale = ((BaseUnityPlugin)this).Config.Bind<float>("Display", "UiScale", 1f, "Extra scale of the panel (0.7 - 1.8).");
		_cfgCharge = ((BaseUnityPlugin)this).Config.Bind<bool>("Economy", "ChargeMoney", true, "Building fortifications costs the country's gold (the game's own treasury).");
		_cfgMaint = ((BaseUnityPlugin)this).Config.Bind<bool>("Economy", "Maintenance", false, "Every in-game month each country pays for the upkeep of its fortifications.");
		_cfgAi = ((BaseUnityPlugin)this).Config.Bind<bool>("Economy", "AiBuilds", false, "Countries at war build modest fortifications on their own. Needs ChargeMoney.");
		_cfgCostScale = ((BaseUnityPlugin)this).Config.Bind<float>("Economy", "CostMultiplier", 1f, "Multiplier for building and upkeep prices (0.25 - 4).");
		_cfgMapKey = ((BaseUnityPlugin)this).Config.Bind<Key>("General", "MapKey", (Key)94, "Key that shows or hides the fortifications on the map without opening the menu.");
		_cfgLevelNumbers = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "ShowLevelNumbers", true, "Show the level number on the fortifications (when the map is zoomed in enough).");
		_cfgMenuSize = ((BaseUnityPlugin)this).Config.Bind<float>("Display", "MenuSize", 0.8f, "Size of the game-style menu (0.5 - 1.5).");
		_cfgGameUi = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "GameStyleMenu", true, "Build the menu from the game's own settings window look. Turn off to use the simple built-in panel.");
		_cfgAiLineRate = ((BaseUnityPlugin)this).Config.Bind<float>("Economy", "AiDefenseLineFrequency", 1f, "How often countries build long defense lines behind the front (0 = never, 4 = very often).");
		_cfgAiMaxLevel = ((BaseUnityPlugin)this).Config.Bind<int>("Economy", "AiMaxLevel", 5, new ConfigDescription("The strongest level countries build along their borders (cities and the capital get a bit more).", (AcceptableValueBase)(object)new AcceptableValueRange<int>(1, 10), Array.Empty<object>()));
		_cfgBright = ((BaseUnityPlugin)this).Config.Bind<float>("Display", "Brightness", 1.35f, "How brightly the fortifications glow (0.5 - 2.5).");
		_cfgRefund = ((BaseUnityPlugin)this).Config.Bind<bool>("Economy", "RefundOnDemolish", true, "Part of the price is given back when a fortification is demolished.");
		_cfgRefundPct = ((BaseUnityPlugin)this).Config.Bind<float>("Economy", "RefundShare", 0.5f, "Share of the price that is given back (0 - 1).");
		_cfgRemoveOnCapture = ((BaseUnityPlugin)this).Config.Bind<bool>("Balance", "RemoveOnCapture", true, "Fortifications are destroyed when their tile is captured. If off, the new owner keeps them.");
		_cfgAiRate = ((BaseUnityPlugin)this).Config.Bind<float>("Economy", "AiFrequency", 1f, "How often countries build fortifications on their own (0.25 - 4, 1 = normal).");
		_cfgWear = ((BaseUnityPlugin)this).Config.Bind<bool>("Balance", "AttacksWearFortifications", false, "Every enemy attack slightly damages the fortification it hits; damaged fortifications leak more and drop a level when worn out.");
		_cfgWearRate = ((BaseUnityPlugin)this).Config.Bind<float>("Balance", "WearSpeed", 1f, "How fast attacks wear fortifications down (0.25 - 4, 1 = normal).");
		_cfgLegend = ((BaseUnityPlugin)this).Config.Bind<bool>("Display", "Legend", true, "Show the level legend on the map.");
		_cfgBonus = ((BaseUnityPlugin)this).Config.Bind<float>("Balance", "DurabilityPerLevel", 0.5f, "Extra tile durability per fortification level (0 - 1).");
		for (int i = 1; i <= 10; i++)
		{
			_cfgLeak[i] = ((BaseUnityPlugin)this).Config.Bind<float>("Balance", "BreakthroughChanceLevel" + i, LeakDefault[i], "Chance (0 - 1) that one enemy attack attempt gets through a level " + i + " fortification. Lower = stronger.");
		}
		ApplyBalance();
		_cfgLang = ((BaseUnityPlugin)this).Config.Bind<string>("General", "Language", DefaultLanguage(), "Interface language: ru, en, es, de, fr, zh.");
		ApplyLanguage();
		_cfgProtectPlans = ((BaseUnityPlugin)this).Config.Bind<bool>("Compatibility", "ProtectSkepticPlans", true, "Skeptic's Sillier Modpack also uses the P key to toggle its war plans. When this mod's hotkey is pressed, undo that toggle so only the fortification map reacts.");
		try
		{
			new Harmony("com.fortifications.aoc").Patch((MethodBase)AccessTools.Method(typeof(LandTile), "AttemptToTakeTile", (Type[])null, (Type[])null), new HarmonyMethod(typeof(Plugin).GetMethod("AttemptPrefix", BindingFlags.Static | BindingFlags.Public))
			{
				priority = 0
			}, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			Logger.LogInfo((object)"Fortifications: battle hook installed.");
		}
		catch (Exception ex2)
		{
			Logger.LogError((object)("Fortifications: could not hook the battle logic, fortifications will NOT work: " + ex2.Message));
		}
		try
		{
			new Harmony("com.fortifications.aoc.save").Patch((MethodBase)AccessTools.Method(typeof(PersistentDataManager), "SaveGame", (Type[])null, (Type[])null), (HarmonyMethod)null, new HarmonyMethod(typeof(Plugin).GetMethod("SaveGamePostfix", BindingFlags.Static | BindingFlags.Public)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
		}
		catch (Exception ex3)
		{
			Logger.LogWarning((object)("Fortifications: could not hook game saving: " + ex3.Message));
		}
		try
		{
			new Harmony("com.fortifications.aoc.click").Patch((MethodBase)AccessTools.Method(typeof(MapUtils), "GetClickTarget", (Type[])null, (Type[])null), (HarmonyMethod)null, new HarmonyMethod(typeof(Plugin).GetMethod("ClickPostfix", BindingFlags.Static | BindingFlags.Public))
			{
				priority = 0
			}, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
		}
		catch (Exception ex4)
		{
			Logger.LogWarning((object)("Fortifications: could not hook map clicks (the brush will also select countries): " + ex4.Message));
		}
		Logger.LogInfo((object)("Fortifications 1.0.4 loaded. " + ((object)_cfgHotkey.Value/*cast due to constrained. prefix*/).ToString() + " opens the menu, " + ((object)_cfgMapKey.Value/*cast due to constrained. prefix*/).ToString() + " shows the fortifications."));
	}

	private void ApplyBalance()
	{
		for (int i = 1; i <= 10; i++)
		{
			LeakLive[i] = Mathf.Clamp(_cfgLeak[i].Value, 0f, 1f);
		}
		_bonusPerLevel = Mathf.Clamp(_cfgBonus.Value, 0f, 1f);
	}

	private static float Roll()
	{
		lock (RngLock)
		{
			return (float)Rng.NextDouble();
		}
	}

	public static float AbsorbChance(int level)
	{
		if (level <= 0)
		{
			return 0f;
		}
		if (level > 10)
		{
			level = 10;
		}
		return 1f - LeakLive[level];
	}

	public static int HealthBonus(int level)
	{
		if (level <= 0)
		{
			return 0;
		}
		return (int)((float)Math.Min(level, 10) * _bonusPerLevel + 0.001f);
	}

	public static bool AttemptPrefix(LandTile __instance, Nation __0)
	{
		try
		{
			Plugin instance = _instance;
			if ((Object)(object)instance == (Object)null || __instance == null || __0 == null || instance._forts.Count == 0 || instance._gridW <= 0)
			{
				return true;
			}
			int key = __instance.y * instance._gridW + __instance.x;
			if (!instance._forts.TryGetValue(key, out var value))
			{
				return true;
			}
			Nation owner = __instance.owner;
			if (owner == null)
			{
				return true;
			}
			if (!ClaimFort(value, owner))
			{
				if (Time.unscaledTime >= instance._validateAfter)
				{
					instance._forts.Remove(key);
					instance._dirty = true;
					instance._overlayDirty = true;
				}
				return true;
			}
			if (owner == __0 || !owner.IsWarEnemyOf(__0))
			{
				return true;
			}
			int num = Mathf.Clamp(value.Level, 1, 10);
			float num2 = LeakLive[num];
			if (_wearOn)
			{
				num2 += (1f - num2) * (1f - Mathf.Clamp01(value.Integrity)) * 0.3f;
				int num3 = (int)(Mathf.Clamp01(value.Integrity) * 12f);
				value.Integrity -= 0.004f * _wearRate / (1f + 0.15f * (float)(num - 1));
				if ((int)(Mathf.Clamp01(value.Integrity) * 12f) != num3)
				{
					instance._overlayDirty = true;
				}
				if (value.Integrity <= 0f && instance.WearOut(key, value, __instance))
				{
					return true;
				}
				num = Mathf.Clamp(value.Level, 1, 10);
			}
			if (Roll() < num2)
			{
				return true;
			}
			SetHealth(__instance, value.BaseHealth + HealthBonus(num));
			instance._repelled++;
			if (instance._panelOpen && instance._cfgFlash.Value)
			{
				instance._flash[key] = Time.unscaledTime;
			}
			return false;
		}
		catch
		{
			return true;
		}
	}

	private static bool ClaimFort(FortData f, Nation owner)
	{
		if (f.OwnerId == ((NationBase)owner).id)
		{
			return true;
		}
		if (_removeOnCapture)
		{
			return false;
		}
		f.OwnerId = ((NationBase)owner).id;
		return true;
	}

	private bool WearOut(int key, FortData f, LandTile tile)
	{
		_dirty = true;
		_overlayDirty = true;
		if (f.Level <= 1)
		{
			_forts.Remove(key);
			SetHealth(tile, Math.Min(GetHealth(tile), f.BaseHealth));
			return true;
		}
		f.Level--;
		f.Integrity = 1f;
		SetHealth(tile, f.BaseHealth + HealthBonus(f.Level));
		return false;
	}

	public static void SaveGamePostfix(bool __0)
	{
		if (!((Object)(object)_instance == (Object)null))
		{
			if (__0)
			{
				_instance._scenarioSavePending = true;
				return;
			}
			_instance._savedInSession = true;
			_instance._saveNow = true;
		}
	}

	public static void ClickPostfix(ref MapUtils.ClickTarget __result)
	{
		Plugin instance = _instance;
		if (!((Object)(object)instance == (Object)null) && instance._panelOpen && (instance._mouseOverPanel || instance._tool == ToolMode.Brush || instance._tool == ToolMode.Eraser))
		{
			__result = (MapUtils.ClickTarget)2;
		}
	}

	private static int GetHealth(LandTile t)
	{
		try
		{
			if (_healthField == null)
			{
				_healthField = typeof(LandTile).GetField("health", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			}
			return (_healthField != null) ? Convert.ToInt32(_healthField.GetValue(t)) : 0;
		}
		catch
		{
			return 0;
		}
	}

	private static void SetHealth(LandTile t, int value)
	{
		try
		{
			if (_healthField == null)
			{
				_healthField = typeof(LandTile).GetField("health", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			}
			if (_healthField != null)
			{
				_healthField.SetValue(t, value);
			}
		}
		catch
		{
		}
	}

	private static int TerrainHealthOf(LandTile t)
	{
		try
		{
			if (!_terrainHealthResolved)
			{
				_terrainHealthResolved = true;
				_terrainHealthMethod = typeof(MapUtils).GetMethod("GetTerrainHealth", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			}
			if (_terrainHealthMethod != null)
			{
				object value = _terrainHealthMethod.Invoke(null, new object[1] { t.type });
				return Math.Max(0, Convert.ToInt32(value));
			}
		}
		catch
		{
		}
		return Math.Max(0, GetHealth(t));
	}

	private static bool IsMouseOverGameUi()
	{
		try
		{
			if (!_overUiResolved)
			{
				_overUiResolved = true;
				_overUiMethod = typeof(MapUtils).GetMethod("isMouseOverUI", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			}
			if (_overUiMethod != null)
			{
				return (bool)_overUiMethod.Invoke(null, null);
			}
		}
		catch
		{
		}
		return false;
	}

	private int KeyOf(LandTile t)
	{
		return t.y * _gridW + t.x;
	}

	private LandTile TileOfKey(int key)
	{
		if (_grid == null || _gridW <= 0)
		{
			return null;
		}
		return _grid.GetValue(key % _gridW, key / _gridW, false);
	}

	private FortData FortAt(LandTile t)
	{
		if (t == null || _gridW <= 0)
		{
			return null;
		}
		if (!_forts.TryGetValue(KeyOf(t), out var value))
		{
			return null;
		}
		Nation owner = t.owner;
		if (owner == null || !ClaimFort(value, owner))
		{
			return null;
		}
		return value;
	}

	private bool RaisePrice(FortData f, int level, out int cost)
	{
		cost = 0;
		if (f == null)
		{
			cost = (_cfgCharge.Value ? UpgradeCost(0, level) : 0);
			return true;
		}
		if (_wearOn && f.Integrity < 0.995f)
		{
			cost = (_cfgCharge.Value ? RepairCost(f.Level, f.Integrity) : 0);
			return true;
		}
		return false;
	}

	private int RefundFor(FortData f)
	{
		if (f == null || !_cfgCharge.Value || !_cfgRefund.Value)
		{
			return 0;
		}
		return Mathf.FloorToInt((float)UpgradeCost(0, f.Level) * Mathf.Clamp01(_cfgRefundPct.Value));
	}

	private static void GiveGold(Nation nation, int amount)
	{
		if (amount <= 0)
		{
			return;
		}
		try
		{
			nation.StoredBns += amount;
		}
		catch
		{
		}
	}

	private bool ApplyLevel(LandTile t, int level, Dictionary<int, FortData> undo, BatchStats stats)
	{
		if (t == null || _gridW <= 0)
		{
			return false;
		}
		Nation owner = t.owner;
		if (owner == null || ((NationBase)owner).destroyed)
		{
			return false;
		}
		if (!t.isOwnableLand())
		{
			return false;
		}
		int key = KeyOf(t);
		_forts.TryGetValue(key, out var value);
		if (value != null && !ClaimFort(value, owner))
		{
			_forts.Remove(key);
			value = null;
		}
		if (level <= 0)
		{
			if (value == null)
			{
				return false;
			}
			if (undo != null && !undo.ContainsKey(key))
			{
				undo[key] = value.Clone();
			}
			int num = RefundFor(value);
			_forts.Remove(key);
			SetHealth(t, Math.Min(GetHealth(t), value.BaseHealth));
			GiveGold(owner, num);
			_dirty = true;
			_overlayDirty = true;
			if (stats != null)
			{
				stats.Changed++;
				stats.Refunded += num;
			}
			return true;
		}
		level = Math.Min(level, 10);
		if (!RaisePrice(value, level, out var cost))
		{
			return false;
		}
		if (cost > 0 && !TryPay(owner, cost))
		{
			if (stats != null)
			{
				stats.Unaffordable++;
			}
			return false;
		}
		if (undo != null && !undo.ContainsKey(key))
		{
			undo[key] = value?.Clone();
		}
		if (value == null)
		{
			value = new FortData
			{
				BaseHealth = TerrainHealthOf(t),
				Level = level
			};
			_forts[key] = value;
		}
		value.OwnerId = ((NationBase)owner).id;
		value.Integrity = 1f;
		SetHealth(t, value.BaseHealth + HealthBonus(value.Level));
		_dirty = true;
		_overlayDirty = true;
		if (stats != null)
		{
			stats.Changed++;
			stats.Spent += cost;
		}
		return true;
	}

	private void RestoreUndo(Dictionary<int, FortData> snapshot)
	{
		foreach (KeyValuePair<int, FortData> item in snapshot)
		{
			LandTile val = TileOfKey(item.Key);
			if (item.Value == null)
			{
				if (_forts.TryGetValue(item.Key, out var value))
				{
					_forts.Remove(item.Key);
					if (val != null)
					{
						SetHealth(val, Math.Min(GetHealth(val), value.BaseHealth));
					}
				}
			}
			else
			{
				_forts[item.Key] = item.Value;
				if (val != null && val.owner != null && ((NationBase)val.owner).id == item.Value.OwnerId)
				{
					SetHealth(val, item.Value.BaseHealth + HealthBonus(item.Value.Level));
				}
			}
		}
		if (_undoRefund != 0)
		{
			try
			{
				Nation n = Events.GetN(_undoRefundId);
				if (n != null && !((NationBase)n).destroyed)
				{
					n.StoredBns = Math.Max(0, n.StoredBns + _undoRefund);
				}
			}
			catch
			{
			}
		}
		_undoRefund = 0;
		_dirty = true;
		_overlayDirty = true;
	}

	private void SetUndo(Dictionary<int, FortData> undo, BatchStats stats, Nation owner)
	{
		if (undo != null && undo.Count != 0)
		{
			_undo = undo;
			_undoRefund = ((stats != null) ? (stats.Spent - stats.Refunded) : 0);
			_undoRefundId = owner?.id ?? (-1);
		}
	}

	private int BrushAt(int cx, int cy, int radius, int level, Dictionary<int, FortData> undo, BatchStats stats)
	{
		if (_grid == null)
		{
			return 0;
		}
		Nation selected = GetSelected();
		if (selected == null)
		{
			return 0;
		}
		int num = 0;
		float num2 = (float)(radius * radius) + (float)radius * 0.5f;
		for (int i = -radius; i <= radius; i++)
		{
			for (int j = -radius; j <= radius; j++)
			{
				if ((float)(j * j + i * i) > num2)
				{
					continue;
				}
				int num3 = cx + j;
				int num4 = cy + i;
				if (!_grid.IsOutsideGrid(num3, num4))
				{
					LandTile value = _grid.GetValue(num3, num4, false);
					if (value != null && value.owner == selected && ApplyLevel(value, level, undo, stats))
					{
						num++;
					}
				}
			}
		}
		return num;
	}

	private void ProbeBrush(int cx, int cy, int radius, int level, out int tiles, out int cost)
	{
		tiles = 0;
		cost = 0;
		Nation selected = GetSelected();
		if (_grid == null || selected == null)
		{
			return;
		}
		float num = (float)(radius * radius) + (float)radius * 0.5f;
		for (int i = -radius; i <= radius; i++)
		{
			for (int j = -radius; j <= radius; j++)
			{
				if ((float)(j * j + i * i) > num)
				{
					continue;
				}
				int num2 = cx + j;
				int num3 = cy + i;
				if (_grid.IsOutsideGrid(num2, num3))
				{
					continue;
				}
				LandTile value = _grid.GetValue(num2, num3, false);
				if (value == null || value.owner != selected || !value.isOwnableLand())
				{
					continue;
				}
				FortData fortData = FortAt(value);
				int cost2;
				if (level <= 0)
				{
					if (fortData != null)
					{
						tiles++;
					}
				}
				else if (RaisePrice(fortData, level, out cost2))
				{
					tiles++;
					cost += cost2;
				}
			}
		}
	}

	private static bool IsFrontTile(LandTile t, Nation nation, bool onlyEnemies)
	{
		LandTile[] neighbours = t.GetNeighbours();
		if (neighbours == null)
		{
			return false;
		}
		foreach (LandTile val in neighbours)
		{
			if (val != null)
			{
				Nation owner = val.owner;
				if (owner != null && owner != nation && (!onlyEnemies || nation.IsWarEnemyOf(owner)))
				{
					return true;
				}
			}
		}
		return false;
	}

	private List<LandTile> CollectBorderTiles(Nation nation, int depth, bool onlyEnemies, bool fillRest)
	{
		List<LandTile> list = new List<LandTile>();
		HashSet<LandTile> hashSet = new HashSet<LandTile>();
		List<LandTile> list2 = new List<LandTile>();
		foreach (LandTile tile in nation.tiles)
		{
			if (tile != null && tile.isOwnableLand() && IsFrontTile(tile, nation, onlyEnemies))
			{
				hashSet.Add(tile);
				list2.Add(tile);
			}
		}
		for (int i = 1; i <= depth; i++)
		{
			if (list2.Count <= 0)
			{
				break;
			}
			list.AddRange(list2);
			if (i == depth)
			{
				break;
			}
			List<LandTile> list3 = new List<LandTile>();
			for (int j = 0; j < list2.Count; j++)
			{
				LandTile[] neighbours = list2[j].GetNeighbours();
				if (neighbours == null)
				{
					continue;
				}
				foreach (LandTile val in neighbours)
				{
					if (val != null && val.owner == nation && !hashSet.Contains(val))
					{
						hashSet.Add(val);
						list3.Add(val);
					}
				}
			}
			list2 = list3;
		}
		if (fillRest)
		{
			foreach (LandTile tile2 in nation.tiles)
			{
				if (tile2 != null && tile2.isOwnableLand() && !hashSet.Contains(tile2))
				{
					list.Add(tile2);
				}
			}
		}
		return list;
	}

	private List<LandTile> CollectCountryTiles(Nation nation)
	{
		return CollectBorderTiles(nation, 100000, onlyEnemies: false, fillRest: true);
	}

	private int ApplyToTiles(List<LandTile> tiles, int level, Dictionary<int, FortData> undo, BatchStats stats)
	{
		int num = 0;
		for (int i = 0; i < tiles.Count; i++)
		{
			if (ApplyLevel(tiles[i], level, undo, stats))
			{
				num++;
			}
		}
		return num;
	}

	private void Estimate(List<LandTile> tiles, int level, out int count, out int cost)
	{
		count = 0;
		cost = 0;
		for (int i = 0; i < tiles.Count; i++)
		{
			LandTile val = tiles[i];
			if (val == null || val.owner == null)
			{
				continue;
			}
			FortData fortData = FortAt(val);
			int cost2;
			if (level <= 0)
			{
				if (fortData != null)
				{
					count++;
				}
			}
			else if (RaisePrice(fortData, level, out cost2))
			{
				count++;
				cost += cost2;
			}
		}
	}

	private static Nation GetSelected()
	{
		try
		{
			Session instance = Session.Instance;
			return ((Object)(object)instance != (Object)null) ? instance.selectedNation : null;
		}
		catch
		{
			return null;
		}
	}

	private void RefreshGrid()
	{
		SimpleGrid<LandTile> val = null;
		try
		{
			if ((Object)(object)Session.Instance != (Object)null)
			{
				val = Map.grid;
			}
		}
		catch
		{
			val = null;
		}
		if (val != null && (val.width <= 0 || val.height <= 0))
		{
			val = null;
		}
		_grid = val;
		_gridW = val?.width ?? 0;
		_gridH = val?.height ?? 0;
	}

	private static DataCollection GetCollection()
	{
		try
		{
			if (!MySingletonPersistent<PersistentDataManager>.HasInstance())
			{
				return null;
			}
			PersistentDataManager instance = MySingletonPersistent<PersistentDataManager>.Instance;
			if ((Object)(object)instance == (Object)null || !instance.IsThereAnyData())
			{
				return null;
			}
			return instance.GetDataCollection();
		}
		catch
		{
			return null;
		}
	}

	private static string SafeSegment(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return "x";
		}
		StringBuilder stringBuilder = new StringBuilder();
		foreach (char c in text)
		{
			stringBuilder.Append((char.IsLetterOrDigit(c) || c == '-' || c == '_') ? c : '_');
		}
		string text2 = stringBuilder.ToString();
		if (text2.Length <= 80)
		{
			return text2;
		}
		return text2.Substring(0, 80);
	}

	private string FortsPath(string key)
	{
		return Path.Combine(_dataDir, "forts_" + key + ".dat");
	}

	private string BucketFor(DataCollection collection, string scenario)
	{
		if (_sessionEditor)
		{
			return "new_" + SafeSegment(scenario);
		}
		string text = ((collection != null) ? (collection.filename ?? "").Trim() : "");
		bool flag = collection != null && (int)collection.dataType == 1;
		bool flag2 = _savedInSession || !string.Equals(text, (_initialFilename ?? "").Trim(), StringComparison.Ordinal);
		if (text.Length > 0 && (flag | flag2))
		{
			return "save_" + SafeSegment(text.ToLowerInvariant());
		}
		return "new_" + SafeSegment(scenario);
	}

	private void CheckSession()
	{
		Session val = null;
		string scenario = "default";
		DataCollection val2 = null;
		try
		{
			val = Session.Instance;
			if ((Object)(object)val != (Object)null && !string.IsNullOrWhiteSpace(val.scenarioName))
			{
				scenario = val.scenarioName;
			}
			if ((Object)(object)val != (Object)null)
			{
				val2 = GetCollection();
			}
		}
		catch
		{
			return;
		}
		_sessionEditor = (Object)(object)val != (Object)null && val.isEditor;
		if (val != _lastSession || val2 != _lastCollection)
		{
			_forts.Clear();
			_flash.Clear();
			ResetEconomyState();
			_undo = null;
			_dirty = false;
			_overlayDirty = true;
			_savedInSession = false;
			_needLoad = false;
			_loadPath = "";
			_stroking = false;
			_stroke = null;
			_validateAfter = Time.unscaledTime + 8f;
			DestroyOverlay();
			_lastSession = val;
			_lastCollection = val2;
			_initialFilename = ((val2 != null) ? (val2.filename ?? "") : "");
			_bucket = BucketFor(val2, scenario);
			if (!((Object)(object)val != (Object)null))
			{
				return;
			}
			if (_bucket.StartsWith("save_", StringComparison.Ordinal))
			{
				string text = FortsPath(_bucket);
				if (File.Exists(text))
				{
					_needLoad = true;
					_loadPath = text;
				}
				return;
			}
			string text2 = ((val2 != null) ? (val2.filename ?? "").Trim() : "");
			if (text2.Length > 0)
			{
				string text3 = FortsPath("scenario_" + SafeSegment(text2.ToLowerInvariant()));
				if (File.Exists(text3))
				{
					_needLoad = true;
					_loadPath = text3;
				}
			}
		}
		else if ((Object)(object)val != (Object)null)
		{
			string text4 = BucketFor(val2, scenario);
			if (text4 != _bucket)
			{
				_bucket = text4;
			}
		}
	}

	private void WriteForts(string path)
	{
		try
		{
			if (_gridW <= 0)
			{
				return;
			}
			using (FileStream output = new FileStream(path, FileMode.Create, FileAccess.Write))
			{
				using BinaryWriter binaryWriter = new BinaryWriter(output);
				binaryWriter.Write(844386886);
				binaryWriter.Write(_gridW);
				binaryWriter.Write(_gridH);
				binaryWriter.Write(_forts.Count);
				foreach (KeyValuePair<int, FortData> fort in _forts)
				{
					binaryWriter.Write(fort.Key);
					binaryWriter.Write((byte)fort.Value.Level);
					binaryWriter.Write(fort.Value.OwnerId);
					binaryWriter.Write((byte)fort.Value.BaseHealth);
					binaryWriter.Write((byte)Mathf.Clamp(Mathf.RoundToInt(fort.Value.Integrity * 255f), 0, 255));
				}
			}
			Logger.LogInfo((object)("Fortifications: wrote " + _forts.Count + " fortified tiles to " + Path.GetFileName(path)));
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Fortifications: save failed: " + ex.Message));
		}
	}

	private void LoadForts(string path)
	{
		try
		{
			using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read))
			{
				using BinaryReader binaryReader = new BinaryReader(input);
				int num = binaryReader.ReadInt32();
				if (num != 827609670 && num != 844386886)
				{
					Logger.LogWarning((object)("Fortifications: unknown file format: " + Path.GetFileName(path)));
					return;
				}
				int num2 = binaryReader.ReadInt32();
				int num3 = binaryReader.ReadInt32();
				if (num2 != _gridW || num3 != _gridH)
				{
					Logger.LogWarning((object)"Fortifications: the saved fortifications belong to a different map size, skipped.");
					return;
				}
				int num4 = binaryReader.ReadInt32();
				for (int i = 0; i < num4; i++)
				{
					int key = binaryReader.ReadInt32();
					int num5 = binaryReader.ReadByte();
					int ownerId = binaryReader.ReadInt32();
					int baseHealth = binaryReader.ReadByte();
					float integrity = ((num == 844386886) ? ((float)(int)binaryReader.ReadByte() / 255f) : 1f);
					if (num5 >= 1 && num5 <= 10)
					{
						_forts[key] = new FortData
						{
							Level = num5,
							OwnerId = ownerId,
							BaseHealth = baseHealth,
							Integrity = integrity
						};
					}
				}
			}
			foreach (KeyValuePair<int, FortData> fort in _forts)
			{
				LandTile val = TileOfKey(fort.Key);
				if (val != null && val.owner != null && ((NationBase)val.owner).id == fort.Value.OwnerId)
				{
					SetHealth(val, fort.Value.BaseHealth + HealthBonus(fort.Value.Level));
				}
			}
			_overlayDirty = true;
			_validateAfter = Time.unscaledTime + 8f;
			Logger.LogInfo((object)("Fortifications: loaded " + _forts.Count + " fortified tiles."));
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Fortifications: load failed: " + ex.Message));
		}
	}

	private bool PurgeStale()
	{
		if (_grid == null || _forts.Count == 0)
		{
			return false;
		}
		if (Time.unscaledTime < _validateAfter)
		{
			return false;
		}
		List<int> list = null;
		foreach (KeyValuePair<int, FortData> fort in _forts)
		{
			LandTile val = TileOfKey(fort.Key);
			Nation val2 = ((val != null) ? val.owner : null);
			if (val2 == null || !ClaimFort(fort.Value, val2))
			{
				if (list == null)
				{
					list = new List<int>();
				}
				list.Add(fort.Key);
			}
		}
		if (list == null)
		{
			return false;
		}
		for (int i = 0; i < list.Count; i++)
		{
			_forts.Remove(list[i]);
		}
		_dirty = true;
		_overlayDirty = true;
		return true;
	}

	private void BindCompat()
	{
		_compatBound = true;
		try
		{
			Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
			foreach (Assembly assembly in assemblies)
			{
				Type type = null;
				try
				{
					type = assembly.GetType("FlagUnitMod.CameraTilt", throwOnError: false);
				}
				catch
				{
				}
				if (!(type == null))
				{
					MethodInfo method = type.GetMethod("ScreenAt", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[2]
					{
						typeof(Camera),
						typeof(Vector3)
					}, null);
					MethodInfo method2 = type.GetMethod("MapOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[2]
					{
						typeof(Camera),
						typeof(Vector3)
					}, null);
					if (method != null && method2 != null && method.ReturnType == typeof(Vector3) && method2.ReturnType == typeof(Vector3))
					{
						_tiltScreenAt = (Func<Camera, Vector3, Vector3>)Delegate.CreateDelegate(typeof(Func<Camera, Vector3, Vector3>), method);
						_tiltMapOf = (Func<Camera, Vector3, Vector3>)Delegate.CreateDelegate(typeof(Func<Camera, Vector3, Vector3>), method2);
						Logger.LogInfo((object)"Fortifications: Skeptic's camera tilt found, map positions follow the tilted view.");
					}
					break;
				}
			}
		}
		catch (Exception ex)
		{
			_tiltScreenAt = null;
			_tiltMapOf = null;
			Logger.LogWarning((object)("Fortifications: camera tilt link failed, using the normal camera: " + ex.Message));
		}
	}

	private static Vector3 WorldToScreen(Camera cam, Vector3 world)
	{
		Func<Camera, Vector3, Vector3> tiltScreenAt = _tiltScreenAt;
		if (tiltScreenAt != null)
		{
			try
			{
				return tiltScreenAt(cam, world);
			}
			catch
			{
				_tiltScreenAt = null;
			}
		}
		return cam.WorldToScreenPoint(world);
	}

	private static Vector3 ScreenToWorld(Camera cam, Vector3 screen)
	{
		Func<Camera, Vector3, Vector3> tiltMapOf = _tiltMapOf;
		if (tiltMapOf != null)
		{
			try
			{
				return tiltMapOf(cam, screen);
			}
			catch
			{
				_tiltMapOf = null;
			}
		}
		return cam.ScreenToWorldPoint(screen);
	}

	private bool ResolvePlans()
	{
		if (_plansValue != null && _plansEntry != null)
		{
			return true;
		}
		if (_plansTries >= 6 || Time.unscaledTime < _plansNextTry)
		{
			return false;
		}
		_plansTries++;
		_plansNextTry = Time.unscaledTime + 5f;
		try
		{
			Type type = AccessTools.TypeByName("OrderDesk");
			if (type == null)
			{
				return false;
			}
			FieldInfo field = type.GetField("ShowPlans", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (field == null)
			{
				return false;
			}
			object value = field.GetValue(null);
			if (value == null)
			{
				return false;
			}
			PropertyInfo property = value.GetType().GetProperty("Value");
			if (property == null || property.PropertyType != typeof(bool))
			{
				return false;
			}
			_plansEntry = value;
			_plansValue = property;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private void LateUpdate()
	{
		try
		{
			if (_cfgProtectPlans.Value && ResolvePlans())
			{
				bool flag = (bool)_plansValue.GetValue(_plansEntry, null);
				if (_hotkeyFrame == Time.frameCount && _plansKnown && flag != _plansLast)
				{
					_plansValue.SetValue(_plansEntry, _plansLast, null);
					return;
				}
				_plansLast = flag;
				_plansKnown = true;
			}
		}
		catch
		{
			_plansEntry = null;
			_plansValue = null;
		}
	}

	private static int UpgradeCost(int from, int to)
	{
		from = Mathf.Clamp(from, 0, 10);
		to = Mathf.Clamp(to, 0, 10);
		if (to <= from)
		{
			return 0;
		}
		int num = CostCum[to] - CostCum[from];
		return Math.Max(1, Mathf.CeilToInt((float)num * _costScaleLive));
	}

	private static int RepairCost(int level, float integrity)
	{
		level = Mathf.Clamp(level, 1, 10);
		int val = Mathf.CeilToInt((float)CostCum[level] * _costScaleLive * (1f - Mathf.Clamp01(integrity)) * 0.5f);
		return Math.Max(1, val);
	}

	private static float MaintPerTile(int level)
	{
		if (level <= 0)
		{
			return 0f;
		}
		return 0.04f * Mathf.Pow((float)Mathf.Min(level, 10), 1.3f) * _costScaleLive;
	}

	private static bool TryPay(Nation nation, int amount)
	{
		if (amount <= 0)
		{
			return true;
		}
		try
		{
			int storedBns = nation.StoredBns;
			if (storedBns < amount)
			{
				return false;
			}
			nation.StoredBns = storedBns - amount;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryGetIncome(Nation nation, out int income)
	{
		income = 0;
		try
		{
			if (!_incomeResolved)
			{
				_incomeResolved = true;
				_incomeMethod = typeof(Nation).GetMethod("GetIncomeThisCycle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			}
			if (_incomeMethod == null)
			{
				return false;
			}
			income = Convert.ToInt32(_incomeMethod.Invoke(nation, null));
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static string FormatGold(int value)
	{
		return value.ToString("N0");
	}

	private static float RandRange(float min, float max)
	{
		return min + Roll() * (max - min);
	}

	private static bool RollP(float probability)
	{
		return Roll() < probability;
	}

	private void TickEconomy()
	{
		_costScaleLive = Mathf.Clamp(_cfgCostScale.Value, 0.25f, 4f);
		_wearOn = _cfgWear.Value;
		_removeOnCapture = _cfgRemoveOnCapture.Value;
		_wearRate = Mathf.Clamp(_cfgWearRate.Value, 0.25f, 4f);
		if (Time.unscaledTime >= _nextMonthCheck)
		{
			_nextMonthCheck = Time.unscaledTime + 0.5f;
			if (TryMonthKey(out var key))
			{
				if (_lastMonthKey == int.MinValue)
				{
					_lastMonthKey = key;
				}
				else if (key != _lastMonthKey)
				{
					_lastMonthKey = key;
					if (_cfgMaint.Value && _grid != null)
					{
						ChargeMaintenance();
					}
				}
			}
		}
		if (AiActive)
		{
			PumpAi();
		}
	}

	private void ResetEconomyState()
	{
		_ai.Clear();
		_maintCarry.Clear();
		_lastMonthKey = int.MinValue;
		_aiCursor = 0;
		_aiBuilt = 0;
		_aiSpent = 0;
		_aiPlans = 0;
		_aiLogLeft = 12;
		_undoRefund = 0;
	}

	private static bool TryMonthKey(out int key)
	{
		key = 0;
		try
		{
			Events instance = MySingleton<Events>.Instance;
			if ((Object)(object)instance == (Object)null)
			{
				return false;
			}
			key = TimeFunctions.GetCurrentYear() * 100000 + TimeFunctions.InGameSecondsToMonth(instance.inGameTime);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static Nation NationById(int id)
	{
		try
		{
			Nation n = Events.GetN(id);
			return (n != null && !((NationBase)n).destroyed) ? n : null;
		}
		catch
		{
			return null;
		}
	}

	private void ChargeMaintenance()
	{
		Dictionary<int, List<int>> dictionary = new Dictionary<int, List<int>>();
		Dictionary<int, double> dictionary2 = new Dictionary<int, double>();
		foreach (KeyValuePair<int, FortData> fort in _forts)
		{
			int ownerId = fort.Value.OwnerId;
			if (!dictionary.TryGetValue(ownerId, out var value))
			{
				value = (dictionary[ownerId] = new List<int>());
				dictionary2[ownerId] = 0.0;
			}
			value.Add(fort.Key);
			dictionary2[ownerId] += MaintPerTile(fort.Value.Level);
		}
		int num = 0;
		int num2 = 0;
		foreach (KeyValuePair<int, double> item in dictionary2)
		{
			Nation val = NationById(item.Key);
			if (val == null)
			{
				continue;
			}
			_maintCarry.TryGetValue(item.Key, out var value2);
			double num3 = item.Value + value2;
			int num4 = (int)Math.Floor(num3);
			_maintCarry[item.Key] = num3 - (double)num4;
			if (num4 <= 0)
			{
				continue;
			}
			int storedBns = val.StoredBns;
			if (storedBns >= num4)
			{
				val.StoredBns = storedBns - num4;
				num += num4;
				continue;
			}
			int num5 = Math.Max(0, storedBns);
			if (num5 > 0)
			{
				val.StoredBns = storedBns - num5;
			}
			num += num5;
			float num6 = (float)(num4 - num5) / (float)num4;
			List<int> list2 = dictionary[item.Key];
			int num7 = Mathf.CeilToInt((float)list2.Count * num6 * 0.25f);
			for (int i = 0; i < num7; i++)
			{
				if (list2.Count <= 0)
				{
					break;
				}
				int index = Mathf.Clamp((int)(Roll() * (float)list2.Count), 0, list2.Count - 1);
				DegradeKey(list2[index]);
				num2++;
			}
		}
		_maintLastPaid = num;
		_maintLastDecayed = num2;
	}

	private void DegradeKey(int key)
	{
		if (!_forts.TryGetValue(key, out var value))
		{
			return;
		}
		LandTile val = TileOfKey(key);
		if (value.Level <= 1)
		{
			_forts.Remove(key);
			if (val != null)
			{
				SetHealth(val, Math.Min(GetHealth(val), value.BaseHealth));
			}
		}
		else
		{
			value.Level--;
			if (val != null)
			{
				SetHealth(val, value.BaseHealth + HealthBonus(value.Level));
			}
		}
		_dirty = true;
		_overlayDirty = true;
	}

	private void PumpAi()
	{
		List<Nation> activeNations = Events.activeNations;
		if (activeNations == null || activeNations.Count == 0)
		{
			return;
		}
		int num = Math.Min(4, activeNations.Count);
		for (int i = 0; i < num; i++)
		{
			_aiCursor++;
			if (_aiCursor >= activeNations.Count)
			{
				_aiCursor = 0;
			}
			Nation val = null;
			try
			{
				val = activeNations[_aiCursor];
			}
			catch
			{
			}
			if (val != null)
			{
				AiTick(val);
			}
		}
	}

	private static bool HasBorderEnemy(Nation nation)
	{
		try
		{
			List<Nation> neighbours = nation.neighbours;
			if (neighbours == null)
			{
				return false;
			}
			for (int i = 0; i < neighbours.Count; i++)
			{
				Nation val = neighbours[i];
				if (val != null && !((NationBase)val).destroyed && nation.IsWarEnemyOf(val))
				{
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private void AiTick(Nation nation)
	{
		if (((NationBase)nation).destroyed || ((NationBase)nation).aiDisabled)
		{
			_ai.Remove(((NationBase)nation).id);
			return;
		}
		float time = Time.time;
		float aiRate = AiRate;
		if (!_ai.TryGetValue(((NationBase)nation).id, out var value))
		{
			value = new AiState
			{
				NextThink = time + RandRange(2f, 30f) / aiRate
			};
			_ai[((NationBase)nation).id] = value;
		}
		if (value.ExecuteAt >= 0f)
		{
			if (time >= value.ExecuteAt)
			{
				AiExecute(nation, value);
				value.ExecuteAt = -1f;
				value.PlanKeys = null;
				value.PlanLevels = null;
			}
		}
		else
		{
			if (time < value.NextThink)
			{
				return;
			}
			bool flag = HasBorderEnemy(nation);
			value.NextThink = time + (flag ? RandRange(14f, 28f) : RandRange(35f, 70f)) / aiRate;
			if (flag)
			{
				if (value.WarSince < 0f)
				{
					value.WarSince = time;
					value.ReactDelay = RandRange(8f, 20f) / aiRate;
				}
				if (time - value.WarSince < value.ReactDelay)
				{
					value.NextThink = time + 3f;
					return;
				}
			}
			else
			{
				value.WarSince = -1f;
			}
			if (RollP(flag ? 0.12f : 0.35f))
			{
				return;
			}
			if (_aiPlanFrame == Time.frameCount)
			{
				value.NextThink = time + 0.4f;
				return;
			}
			_aiPlanFrame = Time.frameCount;
			if (BuildAiPlan(nation, value, flag))
			{
				value.ExecuteAt = time + RandRange(3f, 9f) / Mathf.Sqrt(aiRate);
			}
		}
	}

	private static int RandInt(int min, int max)
	{
		return Mathf.Clamp(min + (int)(Roll() * (float)(max - min + 1)), min, max);
	}

	private static void Spread(IEnumerable<LandTile> seeds, int depth, Nation nation, Dictionary<LandTile, int> into)
	{
		Queue<LandTile> queue = new Queue<LandTile>();
		foreach (LandTile seed in seeds)
		{
			if (seed != null && !into.ContainsKey(seed))
			{
				into[seed] = 0;
				queue.Enqueue(seed);
			}
		}
		while (queue.Count > 0)
		{
			LandTile val = queue.Dequeue();
			int num = into[val];
			if (num >= depth)
			{
				continue;
			}
			LandTile[] neighbours = val.GetNeighbours();
			if (neighbours == null)
			{
				continue;
			}
			foreach (LandTile val2 in neighbours)
			{
				if (val2 != null && !into.ContainsKey(val2) && val2.owner == nation)
				{
					into[val2] = num + 1;
					queue.Enqueue(val2);
				}
			}
		}
	}

	private static int FacingNationId(LandTile t, Nation nation)
	{
		LandTile[] neighbours = t.GetNeighbours();
		if (neighbours == null)
		{
			return -1;
		}
		int num = -1;
		foreach (LandTile val in neighbours)
		{
			if (val != null && val.owner != null && val.owner != nation)
			{
				if (nation.IsWarEnemyOf(val.owner))
				{
					return ((NationBase)val.owner).id;
				}
				if (num < 0)
				{
					num = ((NationBase)val.owner).id;
				}
			}
		}
		return num;
	}

	private static int ForeignNeighbours(LandTile t, Nation nation, bool onlyEnemies)
	{
		int num = 0;
		LandTile[] neighbours = t.GetNeighbours();
		if (neighbours == null)
		{
			return 0;
		}
		foreach (LandTile val in neighbours)
		{
			if (val != null && val.owner != null && val.owner != nation && (!onlyEnemies || nation.IsWarEnemyOf(val.owner)))
			{
				num++;
			}
		}
		return num;
	}

	private static LandTile NextOnLine(LandTile end, HashSet<LandTile> allowed, HashSet<LandTile> line)
	{
		LandTile[] neighbours = end.GetNeighbours();
		if (neighbours == null)
		{
			return null;
		}
		LandTile result = null;
		int num = int.MaxValue;
		foreach (LandTile val in neighbours)
		{
			if (val == null || !allowed.Contains(val) || line.Contains(val))
			{
				continue;
			}
			int num2 = 0;
			LandTile[] neighbours2 = val.GetNeighbours();
			if (neighbours2 != null)
			{
				for (int j = 0; j < neighbours2.Length; j++)
				{
					if (neighbours2[j] != null && line.Contains(neighbours2[j]))
					{
						num2++;
					}
				}
			}
			int num3 = num2 * 10 + (int)(Roll() * 9f);
			if (num3 < num)
			{
				num = num3;
				result = val;
			}
		}
		return result;
	}

	private static List<LandTile> WalkLine(LandTile start, int length, HashSet<LandTile> allowed)
	{
		HashSet<LandTile> hashSet = new HashSet<LandTile> { start };
		List<LandTile> list = new List<LandTile> { start };
		LandTile end = start;
		LandTile end2 = start;
		bool flag = true;
		bool flag2 = true;
		while (list.Count < length && (flag | flag2))
		{
			if (flag)
			{
				LandTile val = NextOnLine(end, allowed, hashSet);
				if (val == null)
				{
					flag = false;
				}
				else
				{
					hashSet.Add(val);
					list.Add(val);
					end = val;
				}
			}
			if (list.Count >= length)
			{
				break;
			}
			if (flag2)
			{
				LandTile val2 = NextOnLine(end2, allowed, hashSet);
				if (val2 == null)
				{
					flag2 = false;
					continue;
				}
				hashSet.Add(val2);
				list.Add(val2);
				end2 = val2;
			}
		}
		return list;
	}

	private static List<List<LandTile>> Components(List<LandTile> tiles, HashSet<LandTile> set)
	{
		List<List<LandTile>> list = new List<List<LandTile>>();
		HashSet<LandTile> hashSet = new HashSet<LandTile>();
		for (int i = 0; i < tiles.Count; i++)
		{
			if (hashSet.Contains(tiles[i]))
			{
				continue;
			}
			List<LandTile> list2 = new List<LandTile>();
			Queue<LandTile> queue = new Queue<LandTile>();
			queue.Enqueue(tiles[i]);
			hashSet.Add(tiles[i]);
			while (queue.Count > 0)
			{
				LandTile val = queue.Dequeue();
				list2.Add(val);
				LandTile[] neighbours = val.GetNeighbours();
				if (neighbours == null)
				{
					continue;
				}
				foreach (LandTile val2 in neighbours)
				{
					if (val2 != null && !hashSet.Contains(val2) && set.Contains(val2))
					{
						hashSet.Add(val2);
						queue.Enqueue(val2);
					}
				}
			}
			list.Add(list2);
		}
		return list;
	}

	private bool IsFreeTile(LandTile t)
	{
		return FortAt(t) == null;
	}

	private static int FitLevel(int count, int level, int budget)
	{
		while (level > 1 && count * UpgradeCost(0, level) > budget)
		{
			level--;
		}
		return level;
	}

	private int PickLineLevel(bool war, int maxLevel)
	{
		float num = (war ? RandRange(0.5f, 1f) : RandRange(0.25f, 0.6f));
		return Mathf.Clamp(Mathf.RoundToInt((float)maxLevel * num), 1, maxLevel);
	}

	private bool AddRows(AiPlan plan, List<LandTile> line, Nation nation, HashSet<LandTile> avoid, int rows, int level)
	{
		List<LandTile> list = line;
		for (int i = 0; i < rows; i++)
		{
			int item = ((i >= 2) ? Math.Max(1, level - 1) : level);
			foreach (LandTile item2 in list)
			{
				if (IsFreeTile(item2) && !plan.Used.Contains(item2) && plan.Keys.Count < plan.MaxTiles)
				{
					plan.Used.Add(item2);
					plan.Keys.Add(KeyOf(item2));
					plan.Levels.Add(item);
				}
			}
			if (i == rows - 1)
			{
				break;
			}
			List<LandTile> list2 = new List<LandTile>();
			HashSet<LandTile> hashSet = new HashSet<LandTile>();
			foreach (LandTile item3 in list)
			{
				LandTile[] neighbours = item3.GetNeighbours();
				if (neighbours == null)
				{
					continue;
				}
				foreach (LandTile val in neighbours)
				{
					if (val != null && !hashSet.Contains(val) && !plan.Used.Contains(val) && !avoid.Contains(val) && val.owner == nation && IsFreeTile(val))
					{
						hashSet.Add(val);
						list2.Add(val);
					}
				}
			}
			if (list2.Count == 0)
			{
				break;
			}
			list = list2;
		}
		return true;
	}

	private bool BuildAiPlan(Nation nation, AiState st, bool war)
	{
		int storedBns = nation.StoredBns;
		if (storedBns < (war ? 25 : 120))
		{
			return false;
		}
		List<LandTile> list = new List<LandTile>();
		List<LandTile> list2 = new List<LandTile>();
		HashSet<LandTile> hashSet = new HashSet<LandTile>();
		List<LandTile> list3 = new List<LandTile>();
		LandTile val = null;
		foreach (LandTile tile in nation.tiles)
		{
			if (tile == null || !tile.isOwnableLand())
			{
				continue;
			}
			list.Add(tile);
			try
			{
				if (tile.isTheCapital())
				{
					val = tile;
				}
				else if (tile.city != null)
				{
					list3.Add(tile);
				}
			}
			catch
			{
			}
			if (IsFrontTile(tile, nation, onlyEnemies: false))
			{
				list2.Add(tile);
				hashSet.Add(tile);
			}
		}
		if (list.Count == 0)
		{
			return false;
		}
		int maxLevel = Mathf.Clamp(_cfgAiMaxLevel.Value, 1, 10);
		AiPlan aiPlan = new AiPlan
		{
			MaxTiles = (war ? 60 : 36)
		};
		string text = "";
		if (RollP(0.45f))
		{
			Dictionary<LandTile, int> dictionary = new Dictionary<LandTile, int>();
			Spread(list2, 3, nation, dictionary);
			List<LandTile> list4 = new List<LandTile>(list3);
			if (val != null)
			{
				list4.Add(val);
			}
			Spread(list4, 2, nation, dictionary);
			List<LandTile> list5 = new List<LandTile>();
			HashSet<LandTile> hashSet2 = new HashSet<LandTile>();
			for (int i = 0; i < list.Count; i++)
			{
				if (FortAt(list[i]) != null)
				{
					list5.Add(list[i]);
					hashSet2.Add(list[i]);
				}
			}
			if (list5.Count > 0)
			{
				List<LandTile> list6 = new List<LandTile>();
				List<List<LandTile>> list7 = Components(list5, hashSet2);
				for (int j = 0; j < list7.Count; j++)
				{
					if (list7[j].Count >= 6)
					{
						continue;
					}
					for (int k = 0; k < list7[j].Count; k++)
					{
						if (!dictionary.ContainsKey(list7[j][k]))
						{
							list6.Add(list7[j][k]);
						}
					}
				}
				if (list6.Count > 0)
				{
					AiPlan aiPlan2 = new AiPlan();
					for (int l = 0; l < list6.Count && l < 16; l++)
					{
						aiPlan2.Keys.Add(KeyOf(list6[l]));
						aiPlan2.Levels.Add(0);
					}
					st.Style = (war ? "war " : "peace ") + "clear";
					st.PlanKeys = aiPlan2.Keys;
					st.PlanLevels = aiPlan2.Levels;
					return true;
				}
			}
		}
		int num = Math.Max(15, (int)((float)storedBns * 0.35f));
		int val2 = Math.Min((int)((float)storedBns * (war ? 0.2f : 0.08f)), war ? 700 : 160);
		val2 = Math.Min(val2, storedBns - num);
		if (val2 < 1)
		{
			return false;
		}
		aiPlan.Budget = val2;
		if (_wearOn)
		{
			int num2 = 0;
			for (int m = 0; m < list.Count; m++)
			{
				if (num2 >= 10)
				{
					break;
				}
				FortData fortData = FortAt(list[m]);
				if (fortData != null && !(fortData.Integrity >= 0.7f))
				{
					int num3 = RepairCost(fortData.Level, fortData.Integrity);
					if (num3 <= aiPlan.Budget)
					{
						aiPlan.Budget -= num3;
						aiPlan.Keys.Add(KeyOf(list[m]));
						aiPlan.Levels.Add(fortData.Level);
						aiPlan.Used.Add(list[m]);
						num2++;
					}
				}
			}
			if (num2 > 0)
			{
				text = "repair";
			}
		}
		float num4 = Roll();
		float num5 = Mathf.Clamp(_cfgAiLineRate.Value, 0f, 4f);
		LandTile val3 = null;
		bool flag = false;
		if (val != null && IsFreeTile(val) && num4 < (war ? 0.18f : 0.07f))
		{
			val3 = val;
			flag = true;
		}
		else if (list3.Count > 0 && num4 < (war ? 0.18f : 0.07f) + (war ? 0.08f : 0.03f))
		{
			LandTile val4 = list3[RandInt(0, list3.Count - 1)];
			if (IsFreeTile(val4))
			{
				val3 = val4;
			}
		}
		int num6 = 0;
		if (val3 != null)
		{
			num6 = PlanDistrict(aiPlan, nation, val3, flag, war, maxLevel);
			if (num6 > 0)
			{
				text = text + ((text.Length > 0) ? "+" : "") + (flag ? "capital" : "city");
			}
		}
		else if (list2.Count >= 4)
		{
			Dictionary<int, List<LandTile>> dictionary2 = GroupSectors(list2, nation, war);
			int num7 = PickSector(st, dictionary2, nation, war);
			if (num7 >= 0)
			{
				List<LandTile> sector = dictionary2[num7];
				if (num5 > 0.001f && RollP(Mathf.Min(0.6f, (war ? 0.14f : 0.06f) * num5)))
				{
					num6 = PlanDefenseLine(aiPlan, nation, sector, hashSet, war, maxLevel);
					if (num6 > 0)
					{
						text = text + ((text.Length > 0) ? "+" : "") + "defense line";
					}
				}
				if (num6 == 0)
				{
					num6 = PlanBorderLine(aiPlan, nation, sector, hashSet, war, maxLevel);
					if (num6 > 0)
					{
						text = text + ((text.Length > 0) ? "+" : "") + "border line";
					}
				}
			}
		}
		if (num6 == 0 && !text.StartsWith("repair", StringComparison.Ordinal))
		{
			return false;
		}
		if (aiPlan.Keys.Count == 0)
		{
			return false;
		}
		st.Style = (war ? "war " : "peace ") + text;
		st.PlanKeys = aiPlan.Keys;
		st.PlanLevels = aiPlan.Levels;
		return true;
	}

	private static Dictionary<int, List<LandTile>> GroupSectors(List<LandTile> front, Nation nation, bool war)
	{
		Dictionary<int, List<LandTile>> dictionary = new Dictionary<int, List<LandTile>>();
		for (int i = 0; i < front.Count; i++)
		{
			int num = FacingNationId(front[i], nation);
			if (num < 0)
			{
				continue;
			}
			if (war)
			{
				Nation val = NationById(num);
				if (val == null || !nation.IsWarEnemyOf(val))
				{
					continue;
				}
			}
			if (!dictionary.TryGetValue(num, out var value))
			{
				value = (dictionary[num] = new List<LandTile>());
			}
			value.Add(front[i]);
		}
		return dictionary;
	}

	private int CoveredCount(List<LandTile> tiles)
	{
		int num = 0;
		for (int i = 0; i < tiles.Count; i++)
		{
			if (FortAt(tiles[i]) != null)
			{
				num++;
			}
		}
		return num;
	}

	private int PickSector(AiState st, Dictionary<int, List<LandTile>> sectors, Nation nation, bool war)
	{
		if (st.FocusId >= 0 && sectors.TryGetValue(st.FocusId, out var value) && value.Count >= 4 && (float)CoveredCount(value) / (float)value.Count < 0.7f)
		{
			return st.FocusId;
		}
		int num = -1;
		float num2 = 0f;
		foreach (KeyValuePair<int, List<LandTile>> sector in sectors)
		{
			if (sector.Value.Count < 4)
			{
				continue;
			}
			Nation val = NationById(sector.Key);
			bool flag = val != null && nation.IsWarEnemyOf(val);
			float num3 = (float)CoveredCount(sector.Value) / (float)sector.Value.Count;
			if (!(num3 > 0.85f))
			{
				float num4 = (flag ? 10f : 1f) * (float)sector.Value.Count * (1f - num3) * RandRange(0.9f, 1.1f);
				if (num4 > num2)
				{
					num2 = num4;
					num = sector.Key;
				}
			}
		}
		st.FocusId = num;
		return num;
	}

	private int PlanBorderLine(AiPlan plan, Nation nation, List<LandTile> sector, HashSet<LandTile> frontSet, bool war, int maxLevel)
	{
		List<LandTile> list = new List<LandTile>();
		HashSet<LandTile> hashSet = new HashSet<LandTile>();
		HashSet<LandTile> hashSet2 = new HashSet<LandTile>(sector);
		for (int i = 0; i < sector.Count; i++)
		{
			if (IsFreeTile(sector[i]) && !plan.Used.Contains(sector[i]))
			{
				list.Add(sector[i]);
				hashSet.Add(sector[i]);
			}
		}
		if (list.Count < 4)
		{
			return 0;
		}
		List<List<LandTile>> list2 = Components(list, hashSet);
		List<LandTile> list3 = null;
		LandTile val = null;
		float num = -1f;
		for (int j = 0; j < list2.Count; j++)
		{
			List<LandTile> list4 = list2[j];
			LandTile val2 = null;
			for (int k = 0; k < list4.Count; k++)
			{
				if (val2 != null)
				{
					break;
				}
				LandTile[] neighbours = list4[k].GetNeighbours();
				if (neighbours == null)
				{
					continue;
				}
				for (int l = 0; l < neighbours.Length; l++)
				{
					if (neighbours[l] != null && hashSet2.Contains(neighbours[l]) && FortAt(neighbours[l]) != null)
					{
						val2 = list4[k];
						break;
					}
				}
			}
			float num2 = (float)list4.Count + ((val2 != null) ? 1000f : 0f) + Roll();
			if (num2 > num)
			{
				num = num2;
				list3 = list4;
				val = val2;
			}
		}
		if (list3 == null || list3.Count < 4)
		{
			return 0;
		}
		if (val == null)
		{
			int num3 = -1;
			for (int m = 0; m < list3.Count; m++)
			{
				int num4 = ForeignNeighbours(list3[m], nation, war);
				if (num4 > num3)
				{
					num3 = num4;
					val = list3[m];
				}
			}
		}
		HashSet<LandTile> allowed = new HashSet<LandTile>(list3);
		int num5 = (war ? RandInt(10, 26) : RandInt(6, 14));
		int level = PickLineLevel(war, maxLevel);
		if (RollP(war ? 0.06f : 0.02f))
		{
			level = Math.Min(10, maxLevel + 2);
			num5 = Math.Min(num5, 8);
		}
		List<LandTile> list5 = WalkLine(val, num5, allowed);
		if (list5.Count < 4)
		{
			return 0;
		}
		float num6 = Roll();
		int num7 = ((!war) ? ((num6 < 0.55f) ? 1 : ((num6 < 0.85f) ? 2 : 3)) : ((num6 < 0.3f) ? 1 : ((num6 < 0.6f) ? 2 : 3)));
		int num8 = list5.Count * num7;
		level = FitLevel(num8, level, plan.Budget);
		if (num8 * UpgradeCost(0, level) > plan.Budget)
		{
			num7 = 1;
			if (list5.Count * UpgradeCost(0, level) > plan.Budget)
			{
				return 0;
			}
		}
		int count = plan.Keys.Count;
		AddRows(plan, list5, nation, frontSet, num7, level);
		return FinishLine(plan, count, 4);
	}

	private int PlanDefenseLine(AiPlan plan, Nation nation, List<LandTile> sector, HashSet<LandTile> frontSet, bool war, int maxLevel)
	{
		Dictionary<LandTile, int> dictionary = new Dictionary<LandTile, int>();
		Spread(sector, 9, nation, dictionary);
		int num = (war ? RandInt(4, 6) : RandInt(5, 7));
		List<LandTile> list = null;
		HashSet<LandTile> hashSet = null;
		for (int num2 = num; num2 >= 3; num2--)
		{
			list = new List<LandTile>();
			hashSet = new HashSet<LandTile>();
			foreach (KeyValuePair<LandTile, int> item in dictionary)
			{
				if ((item.Value == num2 || item.Value == num2 + 1) && IsFreeTile(item.Key) && !plan.Used.Contains(item.Key))
				{
					list.Add(item.Key);
					hashSet.Add(item.Key);
				}
			}
			if (list.Count >= 10)
			{
				break;
			}
		}
		if (list == null || list.Count < 10)
		{
			return 0;
		}
		List<List<LandTile>> list2 = Components(list, hashSet);
		List<LandTile> list3 = list2[0];
		for (int i = 1; i < list2.Count; i++)
		{
			if (list2[i].Count > list3.Count)
			{
				list3 = list2[i];
			}
		}
		if (list3.Count < 10)
		{
			return 0;
		}
		HashSet<LandTile> allowed = new HashSet<LandTile>(list3);
		List<LandTile> list4 = WalkLine(list3[RandInt(0, list3.Count - 1)], war ? RandInt(16, 36) : RandInt(12, 24), allowed);
		if (list4.Count < 8)
		{
			return 0;
		}
		int level = Math.Max(1, PickLineLevel(war, maxLevel) - 1);
		level = FitLevel(list4.Count, level, plan.Budget);
		if (list4.Count * UpgradeCost(0, level) > plan.Budget)
		{
			return 0;
		}
		int count = plan.Keys.Count;
		AddRows(plan, list4, nation, frontSet, 1, level);
		return FinishLine(plan, count, 8);
	}

	private int PlanDistrict(AiPlan plan, Nation nation, LandTile center, bool isCapital, bool war, int maxLevel)
	{
		Dictionary<LandTile, int> dictionary = new Dictionary<LandTile, int>();
		Spread(new List<LandTile> { center }, 2, nation, dictionary);
		int val = Mathf.Clamp(maxLevel + 2, 5, 7);
		float num = Roll();
		int num2;
		if (isCapital)
		{
			if (war)
			{
				if (num < 0.65f)
				{
					num2 = 6;
				}
				else
				{
					num2 = ((num < 0.97f) ? 7 : 8);
				}
			}
			else
			{
				num2 = ((num < 0.6f) ? 4 : 5);
			}
		}
		else if (war)
		{
			num2 = ((num < 0.6f) ? 5 : 6);
		}
		else
		{
			num2 = ((num < 0.6f) ? 3 : 4);
		}
		num2 = Math.Min(num2, Math.Max(val, (num2 == 8) ? 8 : 0));
		num2 = Mathf.Clamp(num2, 1, 10);
		List<LandTile> list = new List<LandTile>();
		List<LandTile> list2 = new List<LandTile>();
		foreach (KeyValuePair<LandTile, int> item in dictionary)
		{
			if (IsFreeTile(item.Key) && !plan.Used.Contains(item.Key))
			{
				if (item.Value <= 1)
				{
					list.Add(item.Key);
				}
				else
				{
					list2.Add(item.Key);
				}
			}
		}
		if (list.Count + list2.Count < 5)
		{
			return 0;
		}
		int num3 = Math.Max(1, num2 - 2);
		while (num2 > 1 && list.Count * UpgradeCost(0, num2) + list2.Count * UpgradeCost(0, Math.Max(1, num2 - 2)) > plan.Budget)
		{
			num2--;
		}
		num3 = Math.Max(1, num2 - 2);
		if (list.Count * UpgradeCost(0, num2) > plan.Budget)
		{
			return 0;
		}
		int count = plan.Keys.Count;
		for (int i = 0; i < list.Count; i++)
		{
			if (plan.Keys.Count >= plan.MaxTiles)
			{
				break;
			}
			plan.Used.Add(list[i]);
			plan.Keys.Add(KeyOf(list[i]));
			plan.Levels.Add(num2);
		}
		for (int j = 0; j < list2.Count; j++)
		{
			if (plan.Keys.Count >= plan.MaxTiles)
			{
				break;
			}
			plan.Used.Add(list2[j]);
			plan.Keys.Add(KeyOf(list2[j]));
			plan.Levels.Add(num3);
		}
		return FinishLine(plan, count, 5);
	}

	private int FinishLine(AiPlan plan, int before, int minTiles)
	{
		int num = plan.Keys.Count - before;
		if (num < minTiles)
		{
			for (int num2 = plan.Keys.Count - 1; num2 >= before; num2--)
			{
				LandTile val = TileOfKey(plan.Keys[num2]);
				if (val != null)
				{
					plan.Used.Remove(val);
				}
				plan.Keys.RemoveAt(num2);
				plan.Levels.RemoveAt(num2);
			}
			return 0;
		}
		for (int i = before; i < plan.Keys.Count; i++)
		{
			plan.Budget -= UpgradeCost(0, plan.Levels[i]);
		}
		return num;
	}

	private void AiExecute(Nation nation, AiState st)
	{
		if (nation == null || ((NationBase)nation).destroyed || st.PlanKeys == null)
		{
			return;
		}
		int num = Math.Max(15, (int)((float)nation.StoredBns * 0.25f));
		BatchStats batchStats = new BatchStats();
		for (int i = 0; i < st.PlanKeys.Count; i++)
		{
			LandTile val = TileOfKey(st.PlanKeys[i]);
			if (val == null || val.owner != nation)
			{
				continue;
			}
			int num2 = st.PlanLevels[i];
			int cost;
			if (num2 <= 0)
			{
				ApplyLevel(val, 0, null, batchStats);
			}
			else if (RaisePrice(FortAt(val), num2, out cost))
			{
				if (nation.StoredBns - cost < num)
				{
					break;
				}
				ApplyLevel(val, num2, null, batchStats);
			}
		}
		_aiPlans++;
		_aiBuilt += batchStats.Changed;
		_aiSpent += batchStats.Spent;
		if (_aiLogLeft > 0 && batchStats.Changed > 0)
		{
			_aiLogLeft--;
			Logger.LogInfo((object)("Fortifications AI: " + ((NationBase)nation).name + " (" + st.Style + "): " + batchStats.Changed + " tiles, spent " + batchStats.Spent + ", refunded " + batchStats.Refunded));
		}
	}

	private static string Percent(float v)
	{
		if (!(v < 0.1f))
		{
			return Mathf.RoundToInt(v * 100f) + "%";
		}
		return (v * 100f).ToString("0.0") + "%";
	}

	private string GwNationLine()
	{
		Nation selected = GetSelected();
		if (selected == null)
		{
			return T("noSelCard");
		}
		_statByNation.TryGetValue(((NationBase)selected).id, out var value);
		int num = 0;
		try
		{
			num = ((selected.tiles != null) ? selected.tiles.Count : 0);
		}
		catch
		{
		}
		string text = TF("tilesInfo", num);
		text = ((value == null || value.Count <= 0) ? (text + T("tilesNone")) : (text + TF("tilesFort", value.Count, ((float)value.Sum / (float)value.Count).ToString("0.0"))));
		return "<b>" + ((NationBase)selected).name + "</b>  ·  " + text + "  ·  " + TF("goldFmt", FormatGold(selected.StoredBns));
	}

	private string EstimateLine(Nation selected)
	{
		if (selected == null || !_estValid)
		{
			return " ";
		}
		if (_estCount == 0)
		{
			return "<color=#9AA7B8>" + T("estNone") + "</color>";
		}
		string text = TF("estLine", _estCount, MoneyText(_estCost));
		if (_cfgCharge.Value && _estCost > selected.StoredBns)
		{
			text = "<color=#EB5757>" + text + "  ·  " + T("estShort") + "</color>";
		}
		return text;
	}

	private string LevelStatsLine()
	{
		float num = AbsorbChance(_level);
		return TF("tipChance", Mathf.RoundToInt(num * 100f)) + "   " + TF("tipDur", HealthBonus(_level)) + "\n" + T("statCost") + ": <b>" + MoneyText(UpgradeCost(0, _level)) + "</b>";
	}

	private void GwBuildTab()
	{
		GwInfo(() => GwNationLine(), muted: false);
		GwSection(T("secLevel"));
		GwSlider(T("lvlLabel"), 1f, 10f, whole: true, curve: false, () => _level, (float v) =>
		{
			_level = Mathf.Clamp(Mathf.RoundToInt(v), 1, 10);
			_estNext = 0f;
		}, (float v) => TF("lvShort", Mathf.RoundToInt(v)));
		GwInfo(() => "<color=" + LevelHex(_level) + "><b>" + LevelName(_level) + "</b></color>\n" + LevelHint(_level), muted: false);
		GwInfo(() => LevelStatsLine(), muted: true);
		GwSection(T("secTool"));
		GwChoice(new string[5]
		{
			T("toolView"),
			T("toolBrush"),
			T("toolEraser"),
			T("toolBorder"),
			T("toolCountry")
		}, () => (int)_tool, (int index) =>
		{
			if (index != (int)_tool)
			{
				if ((_tool == ToolMode.Brush || _tool == ToolMode.Eraser) && _stroking)
				{
					EndStroke();
				}
				_tool = (ToolMode)index;
				_estNext = 0f;
				_gwRebuild = true;
			}
		});
		switch (_tool)
		{
		case ToolMode.View:
			GwInfo(() => T("hintView"), muted: true);
			break;
		case ToolMode.Brush:
		case ToolMode.Eraser:
			GwSlider(T("brushSize"), 0f, 8f, whole: true, curve: false, () => _brushRadius, (float v) =>
			{
				_brushRadius = Mathf.Clamp(Mathf.RoundToInt(v), 0, 8);
			}, (float v) => TF("cells", 2 * Mathf.RoundToInt(v) + 1));
			GwInfo(() =>
			{
				Nation selected = GetSelected();
				if (selected == null)
				{
					return T("brushNoSel");
				}
				return (_tool != ToolMode.Brush) ? TF("eraserHint", ((NationBase)selected).name) : (TF("brushHint", ((NationBase)selected).name) + " " + T("raiseHint"));
			}, muted: true);
			break;
		case ToolMode.Border:
			GwSlider(T("borderDepth"), 1f, 8f, whole: true, curve: false, () => _borderDepth, (float v) =>
			{
				_borderDepth = Mathf.Clamp(Mathf.RoundToInt(v), 1, 8);
				_estNext = 0f;
			}, (float v) => TF("cells", Mathf.RoundToInt(v)));
			GwToggle(T("borderEnemies"), () => _borderOnlyEnemies, (bool v) =>
			{
				_borderOnlyEnemies = v;
				_estNext = 0f;
			}, rebuildAfter: false);
			GwInfo(() => EstimateLine(GetSelected()), muted: false);
			GwButtons(new string[2]
			{
				T("btnBorderBuild"),
				T("btnBorderRemove")
			}, (int i) =>
			{
				RunBorder(i == 1);
			}, gold: true);
			GwInfo(() => T("borderHint"), muted: true);
			break;
		default:
			GwInfo(() => EstimateLine(GetSelected()), muted: false);
			GwButtons(new string[2]
			{
				T("btnCountryBuild"),
				T("btnCountryRemove")
			}, (int i) =>
			{
				RunCountry(i == 1);
			}, gold: true);
			GwInfo(() => T("countryHint"), muted: true);
			break;
		}
		bool armedShown = _clearArmed;
		GwButtons(new string[2]
		{
			T("undo"),
			_clearArmed ? T("clearSure") : T("clearAll")
		}, (int i) =>
		{
			if (i == 0)
			{
				if (_undo != null && _undo.Count > 0)
				{
					RestoreUndo(_undo);
					_undo = null;
					Say(T("undone"), MsgOk);
				}
			}
			else if (_forts.Count > 0)
			{
				if (!_clearArmed)
				{
					_clearArmed = true;
					_clearArmedTime = Time.unscaledTime;
				}
				else
				{
					ClearEverything();
				}
				_gwRebuild = true;
			}
		}, gold: false);
		_gwUpdaters.Add(() =>
		{
			if (_clearArmed != armedShown)
			{
				_gwRebuild = true;
			}
		});
	}

	private void GwOverviewTab()
	{
		GwInfo(() =>
		{
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append(TF("ovTotal", _statTotal.ToString("N0"))).Append('\n').Append(TF("ovRepelled", _repelled.ToString("N0")));
			if (_cfgMaint.Value)
			{
				stringBuilder.Append('\n').Append(TF("ovMaint", FormatGold(Mathf.RoundToInt((float)_statMaintTotal))));
			}
			if (AiActive)
			{
				stringBuilder.Append('\n').Append(TF("aiStats", _aiBuilt.ToString("N0"), FormatGold(_aiSpent), _aiPlans.ToString("N0")));
			}
			return stringBuilder.ToString();
		}, muted: false);
		GwSection(T("secDist"));
		GwInfo(() =>
		{
			StringBuilder stringBuilder = new StringBuilder();
			for (int num = 10; num >= 1; num--)
			{
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append('\n');
				}
				stringBuilder.Append("<color=").Append(LevelHex(num)).Append("><b>")
					.Append(TF("lvShort", num))
					.Append("</b></color>   ")
					.Append(_statLevels[num].ToString("N0"));
			}
			return stringBuilder.ToString();
		}, muted: false);
		GwSection(T("secLeaders"));
		GwInfo(() =>
		{
			int num = Math.Min(8, _statSorted.Count);
			if (num == 0)
			{
				return T("noForts");
			}
			StringBuilder stringBuilder = new StringBuilder();
			for (int i = 0; i < num; i++)
			{
				NStat nStat = _statSorted[i];
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append('\n');
				}
				string value = (string.IsNullOrEmpty(nStat.Name) ? TF("countryNum", nStat.Id) : nStat.Name);
				stringBuilder.Append("<b>").Append(value).Append("</b>   ")
					.Append(TF("leaderRow", nStat.Count.ToString("N0"), ((float)nStat.Sum / (float)nStat.Count).ToString("0.0"), nStat.Max));
			}
			return stringBuilder.ToString();
		}, muted: false);
	}

	private void GwEconomyTab()
	{
		GwInfo(() =>
		{
			Nation selected = GetSelected();
			if (selected == null)
			{
				return T("ecoNoSel");
			}
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append("<b>").Append(((NationBase)selected).name).Append("</b>   ")
				.Append(TF("goldFmt", FormatGold(selected.StoredBns)));
			if (TryGetIncome(selected, out var income))
			{
				stringBuilder.Append('\n').Append(TF("ecoIncome", (income >= 0) ? ("+" + income) : income.ToString()));
			}
			if (_cfgMaint.Value)
			{
				_statByNation.TryGetValue(((NationBase)selected).id, out var value);
				stringBuilder.Append('\n').Append(TF("ecoMaintMonthly", FormatGold((value != null) ? Mathf.RoundToInt((float)value.Maint) : 0)));
			}
			return stringBuilder.ToString();
		}, muted: false);
		GwSection(T("secEconomy"));
		GwToggle(T("setCharge"), () => _cfgCharge.Value, (bool v) =>
		{
			_cfgCharge.Value = v;
		}, rebuildAfter: true);
		GwToggle(T("setMaint"), () => _cfgMaint.Value, (bool v) =>
		{
			_cfgMaint.Value = v;
		}, rebuildAfter: false);
		if (!_cfgCharge.Value)
		{
			GwInfo(() => "<color=#F0C060>" + T("aiNeedsCharge") + "</color>", muted: true);
		}
		else
		{
			GwToggle(T("setAi"), () => _cfgAi.Value, (bool v) =>
			{
				_cfgAi.Value = v;
			}, rebuildAfter: true);
			if (_cfgAi.Value)
			{
				GwSlider(T("setAiRate"), 0.25f, 4f, whole: false, curve: false, () => _cfgAiRate.Value, (float v) =>
				{
					_cfgAiRate.Value = Mathf.Round(v * 20f) / 20f;
				}, (float v) => AiRateText(v));
				GwSlider(T("setAiMax"), 1f, 10f, whole: true, curve: false, () => _cfgAiMaxLevel.Value, (float v) =>
				{
					_cfgAiMaxLevel.Value = Mathf.Clamp(Mathf.RoundToInt(v), 1, 10);
				}, (float v) => TF("lvShort", Mathf.RoundToInt(v)));
				GwSlider(T("setAiLines"), 0f, 4f, whole: false, curve: false, () => _cfgAiLineRate.Value, (float v) =>
				{
					_cfgAiLineRate.Value = Mathf.Round(v * 20f) / 20f;
				}, (float v) => (!(v < 0.05f)) ? AiRateText(v) : T("rateOff"));
			}
		}
		GwSlider(T("setCostScale"), 0.25f, 4f, whole: false, curve: false, () => _cfgCostScale.Value, (float v) =>
		{
			_cfgCostScale.Value = Mathf.Round(v * 20f) / 20f;
		}, (float v) => Mathf.RoundToInt(v * 100f) + "%");
		GwToggle(T("setRefund"), () => _cfgRefund.Value, (bool v) =>
		{
			_cfgRefund.Value = v;
		}, rebuildAfter: true);
		if (_cfgRefund.Value)
		{
			GwSlider(T("setRefundPct"), 0f, 1f, whole: false, curve: false, () => _cfgRefundPct.Value, (float v) =>
			{
				_cfgRefundPct.Value = Mathf.Round(v * 20f) / 20f;
			}, (float v) => Mathf.RoundToInt(v * 100f) + "%");
		}
		GwSection(T("secCosts"));
		GwInfo(() =>
		{
			StringBuilder stringBuilder = new StringBuilder();
			for (int i = 1; i <= 10; i++)
			{
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append('\n');
				}
				stringBuilder.Append("<color=").Append(LevelHex(i)).Append("><b>")
					.Append(TF("lvShort", i))
					.Append("</b></color>   ")
					.Append(T("ecoColCost"))
					.Append(' ')
					.Append(FormatGold(UpgradeCost(0, i)))
					.Append("  ·  ")
					.Append(T("ecoColUpkeep"))
					.Append(' ')
					.Append((MaintPerTile(i) * 100f).ToString("0.0"));
			}
			return stringBuilder.ToString();
		}, muted: false);
		GwInfo(() => T("costLegend"), muted: true);
		GwInfo(() => T("maintHow"), muted: true);
		GwInfo(() => T("aiHow"), muted: true);
		if (AiActive)
		{
			GwInfo(() => TF("aiStats", _aiBuilt.ToString("N0"), FormatGold(_aiSpent), _aiPlans.ToString("N0")), muted: false);
		}
	}

	private void GwBalanceTab()
	{
		GwSection(T("secPresets"));
		GwButtons(new string[4]
		{
			T(PresetKeys[0]),
			T(PresetKeys[1]),
			T(PresetKeys[2]),
			T(PresetKeys[3])
		}, (int i) =>
		{
			ApplyPreset(i);
			_gwRebuild = true;
		}, gold: false);
		GwSection(T("secBreakthrough"));
		for (int num = 1; num <= 10; num++)
		{
			int l = num;
			GwSlider(TF("lvShort", l), 0f, 1f, whole: false, curve: true, () => _cfgLeak[l].Value, (float v) =>
			{
				_cfgLeak[l].Value = Mathf.Clamp01(Mathf.Round(v * 1000f) / 1000f);
				ApplyBalance();
			}, (float v) => Percent(v));
		}
		GwInfo(() => T("balHint"), muted: true);
		GwSlider(T("balBonus"), 0f, 1f, whole: false, curve: false, () => _cfgBonus.Value, (float v) =>
		{
			_cfgBonus.Value = Mathf.Round(v * 20f) / 20f;
			ApplyBalance();
		}, (float v) => v.ToString("0.00"));
		GwInfo(() => T("balBonusHint"), muted: true);
		GwToggle(T("setRemoveOnCapture"), () => _cfgRemoveOnCapture.Value, (bool v) =>
		{
			_cfgRemoveOnCapture.Value = v;
		}, rebuildAfter: false);
		GwSection(T("secWear"));
		GwToggle(T("setWear"), () => _cfgWear.Value, (bool v) =>
		{
			_cfgWear.Value = v;
		}, rebuildAfter: true);
		if (_cfgWear.Value)
		{
			GwSlider(T("setWearRate"), 0.25f, 4f, whole: false, curve: false, () => _cfgWearRate.Value, (float v) =>
			{
				_cfgWearRate.Value = Mathf.Round(v * 20f) / 20f;
			}, (float v) => "×" + v.ToString("0.0#"));
		}
		GwInfo(() => T("wearHow"), muted: true);
	}

	private void GwSettingsTab()
	{
		GwSection(T("setLanguage"));
		GwChoice(LangLabels, () => _lang, (int index) =>
		{
			SetLanguage(index);
		});
		GwSection(T("tabSettings"));
		GwButtonRow(() =>
		{
			return T("setHotkey") + ": " + (_waitingKey ? T("pressKey") : ((object)_cfgHotkey.Value/*cast due to constrained. prefix*/).ToString());
		}, () =>
		{
			_waitingKey = !_waitingKey;
			_waitingMapKey = false;
		});
		GwButtonRow(() =>
		{
			return T("setMapKey") + ": " + (_waitingMapKey ? T("pressKey") : ((object)_cfgMapKey.Value/*cast due to constrained. prefix*/).ToString());
		}, () =>
		{
			_waitingMapKey = !_waitingMapKey;
			_waitingKey = false;
		});
		GwSlider(T("setMenuSize"), 0.5f, 1.5f, whole: false, curve: false, () => _cfgMenuSize.Value, (float v) =>
		{
			_cfgMenuSize.Value = Mathf.Round(v * 20f) / 20f;
		}, (float v) => Mathf.RoundToInt(v * 100f) + "%");
		GwSlider(T("setOpacity"), 0.2f, 1f, whole: false, curve: false, () => _cfgOpacity.Value, (float v) =>
		{
			_cfgOpacity.Value = Mathf.Round(v * 20f) / 20f;
		}, (float v) => Mathf.RoundToInt(v * 100f) + "%");
		GwSlider(T("setBright"), 0.5f, 2.5f, whole: false, curve: false, () => _cfgBright.Value, (float v) =>
		{
			_cfgBright.Value = Mathf.Round(v * 20f) / 20f;
		}, (float v) => Mathf.RoundToInt(v * 100f) + "%");
		GwToggle(T("setPulse"), () => _cfgPulse.Value, (bool v) =>
		{
			_cfgPulse.Value = v;
		}, rebuildAfter: false);
		GwToggle(T("setFlash"), () => _cfgFlash.Value, (bool v) =>
		{
			_cfgFlash.Value = v;
		}, rebuildAfter: false);
		GwToggle(T("setTooltip"), () => _cfgTooltip.Value, (bool v) =>
		{
			_cfgTooltip.Value = v;
		}, rebuildAfter: false);
		GwToggle(T("setLegend"), () => _cfgLegend.Value, (bool v) =>
		{
			_cfgLegend.Value = v;
		}, rebuildAfter: false);
		GwToggle(T("setLevelNumbers"), () => _cfgLevelNumbers.Value, (bool v) =>
		{
			_cfgLevelNumbers.Value = v;
		}, rebuildAfter: false);
		GwToggle(T("setGameUi"), () => _cfgGameUi.Value, (bool v) =>
		{
			_cfgGameUi.Value = v;
			if (!v)
			{
				CloseGameUi();
			}
		}, rebuildAfter: false);
		GwSection(T("secHow"));
		GwInfo(() => T("howText"), muted: true);
		GwInfo(() => T("howSave"), muted: true);
	}

	private static bool InitTmp()
	{
		if (!_tmpReady)
		{
			_tmpReady = true;
			_tmpBase = AccessTools.TypeByName("TMPro.TMP_Text");
			_tmpUgui = AccessTools.TypeByName("TMPro.TextMeshProUGUI");
		}
		if (_tmpBase != null)
		{
			return _tmpUgui != null;
		}
		return false;
	}

	private static PropertyInfo TmpProp(string name)
	{
		if (TmpProps.TryGetValue(name, out var value))
		{
			return value;
		}
		value = ((_tmpBase != null) ? _tmpBase.GetProperty(name, BindingFlags.Instance | BindingFlags.Public) : null);
		TmpProps[name] = value;
		return value;
	}

	private static void TmpSet(Component c, string name, object value)
	{
		try
		{
			PropertyInfo propertyInfo = TmpProp(name);
			if ((Object)(object)c != (Object)null && propertyInfo != null && propertyInfo.CanWrite)
			{
				propertyInfo.SetValue(c, value, null);
			}
		}
		catch
		{
		}
	}

	private static object TmpGet(Component c, string name)
	{
		try
		{
			PropertyInfo propertyInfo = TmpProp(name);
			return ((Object)(object)c != (Object)null && propertyInfo != null && propertyInfo.CanRead) ? propertyInfo.GetValue(c, null) : null;
		}
		catch
		{
			return null;
		}
	}

	private static void TmpAlign(Component c, string name)
	{
		try
		{
			PropertyInfo propertyInfo = TmpProp("alignment");
			if ((Object)(object)c != (Object)null && propertyInfo != null)
			{
				propertyInfo.SetValue(c, Enum.Parse(propertyInfo.PropertyType, name), null);
			}
		}
		catch
		{
		}
	}

	private static Component[] TmpIn(Transform t)
	{
		if ((Object)(object)t == (Object)null || _tmpBase == null)
		{
			return new Component[0];
		}
		return ((Component)t).GetComponentsInChildren(_tmpBase, true);
	}

	private static float TmpHeight(Component c, string text, float width)
	{
		try
		{
			MethodInfo method = _tmpBase.GetMethod("GetPreferredValues", new Type[3]
			{
				typeof(string),
				typeof(float),
				typeof(float)
			});
			if (method != null)
			{
				return ((Vector2)method.Invoke(c, new object[3] { text, width, 0f })).y;
			}
		}
		catch
		{
		}
		return 0f;
	}

	private static void TmpFit(Component c, float maxSize)
	{
		TmpSet(c, "enableAutoSizing", true);
		TmpSet(c, "fontSizeMin", 6f);
		TmpSet(c, "fontSizeMax", maxSize);
	}

	private void GwFont(Component c)
	{
		if ((Object)(object)c != (Object)null && _kit != null && _kit.Font != null)
		{
			TmpSet(c, "font", _kit.Font);
		}
	}

	private static void TmpWrap(Component c, bool wrap)
	{
		TmpSet(c, "enableWordWrapping", wrap);
		try
		{
			PropertyInfo propertyInfo = TmpProp("textWrappingMode");
			if ((Object)(object)c != (Object)null && propertyInfo != null)
			{
				propertyInfo.SetValue(c, Enum.Parse(propertyInfo.PropertyType, wrap ? "Normal" : "NoWrap"), null);
			}
		}
		catch
		{
		}
	}

	private static T GwMember<T>(object obj, string name) where T : class
	{
		try
		{
			FieldInfo field = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			return (field != null) ? (field.GetValue(obj) as T) : null;
		}
		catch
		{
			return null;
		}
	}

	private static Transform GwRowUnder(Transform t, Transform ancestor)
	{
		while ((Object)(object)t != (Object)null && (Object)(object)t.parent != (Object)(object)ancestor)
		{
			t = t.parent;
		}
		return t;
	}

	private static bool GwHasBorder(Sprite s)
	{
		if ((Object)(object)s != (Object)null)
		{
			return s.border != Vector4.zero;
		}
		return false;
	}

	private Transform GwPrep(Transform original, GameKit kit)
	{
		if ((Object)(object)original == (Object)null)
		{
			return null;
		}
		GameObject val = Object.Instantiate<GameObject>(((Component)original).gameObject, kit.Hold.transform, false);
		val.SetActive(true);
		Assembly assembly = typeof(SettingsMenu).Assembly;
		MonoBehaviour[] componentsInChildren = val.GetComponentsInChildren<MonoBehaviour>(true);
		foreach (MonoBehaviour val2 in componentsInChildren)
		{
			if (!((Object)(object)val2 == (Object)null))
			{
				Type type = ((object)val2).GetType();
				if (!(type.Assembly != assembly) && !(type.Name == "ButtonSoundTrigger"))
				{
					Object.Destroy((Object)(object)val2);
				}
			}
		}
		return val.transform;
	}

	private GameKit GwHarvest(out string error)
	{
		error = null;
		if (!InitTmp())
		{
			error = "text components not found";
			return null;
		}
		Component val = null;
		Object[] array = Resources.FindObjectsOfTypeAll(typeof(SettingsMenu));
		foreach (Object obj in array)
		{
			Component val2 = (Component)(object)((obj is Component) ? obj : null);
			if ((Object)(object)val2 != (Object)null)
			{
				Scene scene = val2.gameObject.scene;
				if (scene.IsValid())
				{
					val = val2;
					break;
				}
			}
		}
		if ((Object)(object)val == (Object)null)
		{
			error = "the game's settings window was not found";
			return null;
		}
		ScrollRect val3 = GwMember<ScrollRect>(val, "scrollView");
		Slider val4 = GwMember<Slider>(val, "zoomSensitivity");
		Toggle val5 = GwMember<Toggle>(val, "richPresence");
		Button val6 = GwMember<Button>(val, "closeButton");
		if ((Object)(object)val3 == (Object)null || (Object)(object)val3.content == (Object)null || (Object)(object)val4 == (Object)null || (Object)(object)val5 == (Object)null)
		{
			error = "the game's settings window has a different layout";
			return null;
		}
		Transform content = (Transform)(object)val3.content;
		Transform transform = val.transform;
		GameKit gameKit = new GameKit();
		gameKit.Canvas = val.GetComponentInParent<Canvas>();
		if ((Object)(object)gameKit.Canvas != (Object)null)
		{
			gameKit.Canvas = gameKit.Canvas.rootCanvas;
		}
		if ((Object)(object)gameKit.Canvas == (Object)null)
		{
			error = "no canvas";
			return null;
		}
		gameKit.Hold = new GameObject("Fortifications_Kit");
		gameKit.Hold.transform.SetParent(((Component)gameKit.Canvas).transform, false);
		gameKit.Hold.SetActive(false);
		Transform original = GwRowUnder(((Component)val4).transform, content);
		Transform original2 = GwRowUnder(((Component)val5).transform, content);
		gameKit.SliderRow = GwPrep(original, gameKit);
		gameKit.ToggleRow = GwPrep(original2, gameKit);
		if ((Object)(object)gameKit.SliderRow == (Object)null || (Object)(object)gameKit.ToggleRow == (Object)null)
		{
			error = "settings rows not found";
			return null;
		}
		Transform val7 = null;
		for (int j = 0; j < content.childCount; j++)
		{
			if (!((Object)(object)val7 == (Object)null))
			{
				break;
			}
			Transform child = content.GetChild(j);
			if (!((Object)(object)((Component)child).GetComponent<Image>() == (Object)null) && !((Object)(object)((Component)child).GetComponentInChildren<Selectable>(true) != (Object)null) && TmpIn(child).Length != 0)
			{
				val7 = child;
			}
		}
		gameKit.SectionRow = GwPrep(val7, gameKit);
		Transform val8 = null;
		Toggle[] componentsInChildren = ((Component)transform).GetComponentsInChildren<Toggle>(true);
		foreach (Toggle val9 in componentsInChildren)
		{
			if (!((Object)(object)val9.group == (Object)null) && !((Component)val9).transform.IsChildOf(content))
			{
				val8 = ((Component)val9).transform;
				break;
			}
		}
		gameKit.TabToggle = GwPrep(val8, gameKit);
		Image val10 = null;
		if ((Object)(object)val8 != (Object)null)
		{
			Toggle componentInChildren = ((Component)val8).GetComponentInChildren<Toggle>(true);
			if ((Object)(object)componentInChildren != (Object)null)
			{
				Graphic targetGraphic = ((Selectable)componentInChildren).targetGraphic;
				val10 = (Image)(object)((targetGraphic is Image) ? targetGraphic : null);
			}
		}
		Transform val11 = null;
		for (int l = 0; l < transform.childCount; l++)
		{
			if (!((Object)(object)val11 == (Object)null))
			{
				break;
			}
			Transform child2 = transform.GetChild(l);
			if (!((Object)(object)((Component)child2).GetComponent<Image>() == (Object)null) && !((Object)(object)((Component)child2).GetComponentInChildren<Selectable>(true) != (Object)null) && !((Object)(object)((Component)child2).GetComponentInChildren<ScrollRect>(true) != (Object)null) && TmpIn(child2).Length != 0)
			{
				val11 = child2;
			}
		}
		gameKit.Head = GwPrep(val11, gameKit);
		if ((Object)(object)gameKit.Head != (Object)null)
		{
			Component[] array2 = TmpIn(gameKit.Head);
			if (array2.Length != 0 && TmpGet(array2[0], "color") is Color val12 && val12.r * 0.3f + val12.g * 0.59f + val12.b * 0.11f > 0.55f)
			{
				gameKit.LightText = new Color(val12.r, val12.g, val12.b, 1f);
			}
		}
		if ((Object)(object)val3.verticalScrollbar != (Object)null)
		{
			gameKit.Scrollbar = GwPrep(((Component)val3.verticalScrollbar).transform, gameKit);
		}
		Image val13 = ((Component)transform).GetComponent<Image>();
		Rect rect;
		if ((Object)(object)val13 == (Object)null || (Object)(object)val13.sprite == (Object)null)
		{
			float num = 0f;
			Image[] componentsInChildren2 = ((Component)transform).GetComponentsInChildren<Image>(true);
			foreach (Image val14 in componentsInChildren2)
			{
				if (!((Object)(object)val14.sprite == (Object)null) && !((Component)val14).transform.IsChildOf(content))
				{
					RectTransform rectTransform = ((Graphic)val14).rectTransform;
					rect = rectTransform.rect;
					float width = rect.width;
					rect = rectTransform.rect;
					float num2 = Mathf.Abs(width * rect.height);
					if (num2 > num)
					{
						num = num2;
						val13 = val14;
					}
				}
			}
		}
		if ((Object)(object)val13 != (Object)null)
		{
			gameKit.PanelSprite = val13.sprite;
			gameKit.PanelColor = ((Graphic)val13).color;
		}
		object obj2;
		if (!((Object)(object)val6 != (Object)null))
		{
			obj2 = null;
		}
		else
		{
			Graphic targetGraphic2 = ((Selectable)val6).targetGraphic;
			obj2 = ((targetGraphic2 is Image) ? targetGraphic2 : null);
		}
		Image val15 = (Image)obj2;
		if ((Object)(object)val15 == (Object)null || (Object)(object)val15.sprite == (Object)null)
		{
			Button[] componentsInChildren3 = ((Component)transform).GetComponentsInChildren<Button>(true);
			foreach (Button val16 in componentsInChildren3)
			{
				Graphic targetGraphic3 = ((Selectable)val16).targetGraphic;
				Image val17 = (Image)(object)((targetGraphic3 is Image) ? targetGraphic3 : null);
				if ((Object)(object)val17 != (Object)null && (Object)(object)val17.sprite != (Object)null && !((Component)val16).transform.IsChildOf(content))
				{
					val15 = val17;
					break;
				}
			}
		}
		if ((Object)(object)val15 != (Object)null)
		{
			gameKit.ButtonSprite = val15.sprite;
			gameKit.ButtonColor = ((Graphic)val15).color;
		}
		if ((Object)(object)val10 != (Object)null && (Object)(object)val10.sprite != (Object)null)
		{
			gameKit.ButtonSprite = val10.sprite;
			gameKit.ButtonColor = ((Graphic)val10).color;
		}
		Component val18 = GwRowLabel(gameKit.ToggleRow);
		if ((Object)(object)val18 != (Object)null)
		{
			gameKit.Font = TmpGet(val18, "font");
			object obj3 = TmpGet(val18, "color");
			if (obj3 is Color)
			{
				gameKit.TextColor = (Color)obj3;
			}
		}
		float num3 = 0f;
		Transform sliderRow = gameKit.SliderRow;
		RectTransform val19 = (RectTransform)(object)((sliderRow is RectTransform) ? sliderRow : null);
		if ((Object)(object)val19 != (Object)null)
		{
			rect = val19.rect;
			float num4;
			if (!(rect.height > 1f))
			{
				num4 = val19.sizeDelta.y;
			}
			else
			{
				rect = val19.rect;
				num4 = rect.height;
			}
			num3 = num4;
		}
		LayoutElement component = ((Component)gameKit.SliderRow).GetComponent<LayoutElement>();
		if (num3 < 1f && (Object)(object)component != (Object)null)
		{
			num3 = Mathf.Max(component.preferredHeight, component.minHeight);
		}
		gameKit.RowH = Mathf.Clamp((num3 < 1f) ? 36f : num3, 28f, 64f);
		return gameKit;
	}

	private static Component GwRowLabel(Transform row)
	{
		Component[] array = TmpIn(row);
		for (int i = 0; i < array.Length; i++)
		{
			Transform transform = array[i].transform;
			if ((!((Object)(object)((Component)transform).GetComponentInParent<Toggle>() != (Object)null) || !((Object)(object)((Component)((Component)transform).GetComponentInParent<Toggle>()).transform != (Object)(object)row)) && !((Object)(object)((Component)transform).GetComponentInParent<Slider>() != (Object)null))
			{
				return array[i];
			}
		}
		if (array.Length == 0)
		{
			return null;
		}
		return array[0];
	}

	private static void GwAnchor(Transform t, float x0, float y0, float x1, float y1, float oxMin, float oyMin, float oxMax, float oyMax)
	{
		RectTransform val = (RectTransform)(object)((t is RectTransform) ? t : null);
		if (!((Object)(object)val == (Object)null))
		{
			val.anchorMin = new Vector2(x0, y0);
			val.anchorMax = new Vector2(x1, y1);
			val.offsetMin = new Vector2(oxMin, oyMin);
			val.offsetMax = new Vector2(oxMax, oyMax);
		}
	}

	private static void GwStretch(Transform t)
	{
		GwAnchor(t, 0f, 0f, 1f, 1f, 0f, 0f, 0f, 0f);
	}

	private static void GwNoLayout(Transform t)
	{
		LayoutGroup[] components = ((Component)t).GetComponents<LayoutGroup>();
		for (int i = 0; i < components.Length; i++)
		{
			Object.DestroyImmediate((Object)(object)components[i]);
		}
		ContentSizeFitter[] components2 = ((Component)t).GetComponents<ContentSizeFitter>();
		for (int i = 0; i < components2.Length; i++)
		{
			Object.DestroyImmediate((Object)(object)components2[i]);
		}
	}

	private void GwStyleImage(Image img, Sprite sprite, Color color)
	{
		img.sprite = sprite;
		((Graphic)img).color = color;
		img.type = (Image.Type)(GwHasBorder(sprite) ? 1 : 0);
	}

	private Component GwNewText(Transform parent, string name, string text, float size, string align, Color color)
	{
		GameObject val = new GameObject(name, new Type[1] { typeof(RectTransform) });
		val.transform.SetParent(parent, false);
		Component val2 = val.AddComponent(_tmpUgui);
		if (_kit.Font != null)
		{
			TmpSet(val2, "font", _kit.Font);
		}
		TmpSet(val2, "fontSize", size);
		TmpSet(val2, "color", color);
		TmpSet(val2, "richText", true);
		TmpAlign(val2, align);
		TmpSet(val2, "text", text);
		Graphic val3 = (Graphic)(object)((val2 is Graphic) ? val2 : null);
		if ((Object)(object)val3 != (Object)null)
		{
			val3.raycastTarget = false;
		}
		GwStretch(val.transform);
		return val2;
	}

	private GameObject GwNewButton(Transform parent, string text, Action onClick, float fontSize)
	{
		GameObject val = new GameObject("Button", new Type[4]
		{
			typeof(RectTransform),
			typeof(Image),
			typeof(Button),
			typeof(LayoutElement)
		});
		val.transform.SetParent(parent, false);
		Image component = val.GetComponent<Image>();
		GwStyleImage(component, _kit.ButtonSprite, (Color)(((Object)(object)_kit.ButtonSprite != (Object)null) ? _kit.ButtonColor : new Color(0.55f, 0.42f, 0.3f, 1f)));
		Button component2 = val.GetComponent<Button>();
		((Selectable)component2).targetGraphic = (Graphic)(object)component;
		((UnityEvent)component2.onClick).AddListener((UnityAction)(() =>
		{
			try
			{
				if (onClick != null)
				{
					onClick();
				}
			}
			catch (Exception ex)
			{
				Logger.LogWarning((object)("Fortifications button error: " + ex.Message));
			}
		}));
		Component val2 = GwNewText(val.transform, "Text", text, fontSize, "Center", _kit.TextColor);
		TmpFit(val2, fontSize);
		GwAnchor(val2.transform, 0f, 0f, 1f, 1f, 4f, 2f, -4f, -2f);
		return val;
	}

	private void GwOpen()
	{
		Canvas canvas = _kit.Canvas;
		Transform transform = ((Component)canvas).transform;
		RectTransform val = (RectTransform)(object)((transform is RectTransform) ? transform : null);
		Rect rect = val.rect;
		_gwW = Mathf.Max(380f, rect.width * 0.26f);
		rect = val.rect;
		_gwH = Mathf.Max(480f, rect.height * 0.7f);
		_gwRow = _gwH * 0.055f;
		_gwRoot = new GameObject("Fortifications_Window", new Type[4]
		{
			typeof(RectTransform),
			typeof(Canvas),
			typeof(GraphicRaycaster),
			typeof(CanvasGroup)
		});
		_gwRoot.transform.SetParent(((Component)canvas).transform, false);
		_gwGroup = _gwRoot.GetComponent<CanvasGroup>();
		_gwGroup.alpha = 0f;
		_gwOpenTime = Time.unscaledTime;
		Canvas component = _gwRoot.GetComponent<Canvas>();
		component.overrideSorting = true;
		component.sortingOrder = canvas.sortingOrder + 50;
		_gwRect = _gwRoot.GetComponent<RectTransform>();
		RectTransform gwRect = _gwRect;
		Vector2 anchorMin = (_gwRect.anchorMax = new Vector2(0.5f, 0.5f));
		gwRect.anchorMin = anchorMin;
		_gwRect.pivot = new Vector2(0.5f, 0.5f);
		_gwRect.sizeDelta = new Vector2(_gwW, _gwH);
		RectTransform gwRect2 = _gwRect;
		rect = val.rect;
		gwRect2.anchoredPosition = new Vector2(rect.width * 0.5f - _gwW * 0.5f * Mathf.Clamp(_cfgMenuSize.Value, 0.5f, 1.5f) - 24f, 0f);
		((Transform)_gwRect).localScale = Vector3.one * Mathf.Clamp(_cfgMenuSize.Value, 0.5f, 1.5f) * 0.94f;
		_gwCam = (((int)canvas.renderMode == 0) ? null : canvas.worldCamera);
		GameObject val3 = new GameObject("Frame", new Type[2]
		{
			typeof(RectTransform),
			typeof(Image)
		});
		val3.transform.SetParent((Transform)(object)_gwRect, false);
		GwStretch(val3.transform);
		Image component2 = val3.GetComponent<Image>();
		GwStyleImage(component2, _kit.PanelSprite, (Color)(((Object)(object)_kit.PanelSprite != (Object)null) ? _kit.PanelColor : new Color(0.28f, 0.17f, 0.2f, 1f)));
		((Graphic)component2).raycastTarget = true;
		GwBuildTitle(canvas);
		GwBuildTabs();
		GwBuildScroll();
		_gwBuiltLang = _langApplied;
		GwRebuildContent();
	}

	private void GwBuildTitle(Canvas canvas)
	{
		Transform transform;
		if ((Object)(object)_kit.Head != (Object)null)
		{
			transform = Object.Instantiate<GameObject>(((Component)_kit.Head).gameObject, (Transform)(object)_gwRect, false).transform;
			((Component)transform).gameObject.SetActive(true);
			GwNoLayout(transform);
			Component[] array = TmpIn(transform);
			if (array.Length != 0)
			{
				GwFont(array[0]);
				TmpSet(array[0], "text", T("title").ToUpperInvariant());
				TmpAlign(array[0], "Center");
				TmpFit(array[0], _gwH * 0.04f);
			}
		}
		else
		{
			GameObject val = new GameObject("TitleBar", new Type[2]
			{
				typeof(RectTransform),
				typeof(Image)
			});
			val.transform.SetParent((Transform)(object)_gwRect, false);
			GwStyleImage(val.GetComponent<Image>(), _kit.ButtonSprite, (Color)(((Object)(object)_kit.ButtonSprite != (Object)null) ? _kit.ButtonColor : new Color(0.5f, 0.38f, 0.28f, 1f)));
			transform = val.transform;
			TmpFit(GwNewText(transform, "Title", T("title").ToUpperInvariant(), _gwH * 0.034f, "Center", _kit.LightText), _gwH * 0.032f);
		}
		GwAnchor(transform, 0f, 1f, 1f, 1f, 0f, (0f - _gwH) * 0.065f, 0f, 0f);
		RectTransform val2 = (RectTransform)(object)((transform is RectTransform) ? transform : null);
		if ((Object)(object)val2 != (Object)null)
		{
			val2.pivot = new Vector2(0.5f, 1f);
		}
		Graphic component = ((Component)transform).GetComponent<Graphic>();
		if ((Object)(object)component != (Object)null)
		{
			component.raycastTarget = true;
		}
		FortWindowDrag fortWindowDrag = ((Component)transform).gameObject.AddComponent<FortWindowDrag>();
		fortWindowDrag.Target = _gwRect;
		fortWindowDrag.Root = canvas;
		RectTransform component2 = GwNewButton(transform, "X", ClosePanel, _gwH * 0.03f).GetComponent<RectTransform>();
		Vector2 anchorMin = (component2.anchorMax = new Vector2(1f, 0.5f));
		component2.anchorMin = anchorMin;
		component2.pivot = new Vector2(1f, 0.5f);
		component2.sizeDelta = new Vector2(_gwH * 0.05f, _gwH * 0.05f);
		component2.anchoredPosition = new Vector2(-2f, 0f);
		RectTransform component3 = GwNewButton(transform, LangShort[_lang], () =>
		{
			SetLanguage((_lang + 1) % LangCodes.Length);
		}, _gwH * 0.026f).GetComponent<RectTransform>();
		anchorMin = (component3.anchorMax = new Vector2(1f, 0.5f));
		component3.anchorMin = anchorMin;
		component3.pivot = new Vector2(1f, 0.5f);
		component3.sizeDelta = new Vector2(_gwH * 0.075f, _gwH * 0.05f);
		component3.anchoredPosition = new Vector2((0f - _gwH) * 0.056f, 0f);
	}

	private static void GwSetupToggles(List<Toggle> toggles, int selected, ToggleGroup group)
	{
		for (int i = 0; i < toggles.Count; i++)
		{
			toggles[i].SetIsOnWithoutNotify(false);
		}
		for (int j = 0; j < toggles.Count; j++)
		{
			toggles[j].group = group;
		}
		if (selected >= 0 && selected < toggles.Count)
		{
			toggles[selected].SetIsOnWithoutNotify(true);
		}
	}

	private static void GwEqualWidth(Transform t)
	{
		LayoutElement val = ((Component)t).GetComponent<LayoutElement>();
		if ((Object)(object)val == (Object)null)
		{
			val = ((Component)t).gameObject.AddComponent<LayoutElement>();
		}
		val.minWidth = 0f;
		val.preferredWidth = 0f;
		val.flexibleWidth = 1f;
		val.minHeight = 0f;
		val.preferredHeight = 0f;
		val.flexibleHeight = 1f;
	}

	private void GwBuildTabs()
	{
		GameObject val = new GameObject("Tabs", new Type[2]
		{
			typeof(RectTransform),
			typeof(HorizontalLayoutGroup)
		});
		val.transform.SetParent((Transform)(object)_gwRect, false);
		GwAnchor(val.transform, 0f, 1f, 1f, 1f, _gwW * 0.02f, (0f - _gwH) * 0.135f, (0f - _gwW) * 0.02f, (0f - _gwH) * 0.075f);
		((RectTransform)val.transform).pivot = new Vector2(0.5f, 1f);
		HorizontalLayoutGroup component = val.GetComponent<HorizontalLayoutGroup>();
		((HorizontalOrVerticalLayoutGroup)component).childForceExpandWidth = true;
		((HorizontalOrVerticalLayoutGroup)component).childForceExpandHeight = true;
		((HorizontalOrVerticalLayoutGroup)component).childControlWidth = true;
		((HorizontalOrVerticalLayoutGroup)component).childControlHeight = true;
		((HorizontalOrVerticalLayoutGroup)component).spacing = _gwW * 0.01f;
		ToggleGroup val2 = val.AddComponent<ToggleGroup>();
		val2.allowSwitchOff = false;
		List<Toggle> list = new List<Toggle>();
		int selected = -1;
		for (int i = 0; i < GwTabs.Length; i++)
		{
			PanelTab tab = GwTabs[i];
			string text = T(GwTabKeys[i]);
			if ((Object)(object)_kit.TabToggle != (Object)null)
			{
				Transform transform = Object.Instantiate<GameObject>(((Component)_kit.TabToggle).gameObject, val.transform, false).transform;
				((Component)transform).gameObject.SetActive(true);
				GwEqualWidth(transform);
				Component[] array = TmpIn(transform);
				for (int j = 0; j < array.Length; j++)
				{
					GwFont(array[j]);
					TmpSet(array[j], "text", (j == 0) ? text : "");
					TmpFit(array[j], _gwH * 0.034f);
				}
				Toggle componentInChildren = ((Component)transform).GetComponentInChildren<Toggle>(true);
				if (!((Object)(object)componentInChildren != (Object)null))
				{
					continue;
				}
				componentInChildren.onValueChanged = new Toggle.ToggleEvent();
				list.Add(componentInChildren);
				if (tab == _tab)
				{
					selected = list.Count - 1;
				}
				((UnityEvent<bool>)(object)componentInChildren.onValueChanged).AddListener((UnityAction<bool>)((bool on) =>
				{
					if (on && _tab != tab)
					{
						_tab = tab;
						_gwRebuild = true;
					}
				}));
			}
			else
			{
				GwNewButton(val.transform, text, () =>
				{
					_tab = tab;
					_gwRebuild = true;
				}, _gwH * 0.024f).GetComponent<LayoutElement>().flexibleWidth = 1f;
			}
		}
		GwSetupToggles(list, selected, val2);
	}

	private void GwBuildScroll()
	{
		GameObject val = new GameObject("Scroll", new Type[2]
		{
			typeof(RectTransform),
			typeof(ScrollRect)
		});
		val.transform.SetParent((Transform)(object)_gwRect, false);
		GwAnchor(val.transform, 0f, 0f, 1f, 1f, _gwW * 0.025f, _gwH * 0.02f, (0f - _gwW) * 0.025f, (0f - _gwH) * 0.15f);
		GameObject val2 = new GameObject("Viewport", new Type[3]
		{
			typeof(RectTransform),
			typeof(RectMask2D),
			typeof(Image)
		});
		val2.transform.SetParent(val.transform, false);
		GwStretch(val2.transform);
		Image component = val2.GetComponent<Image>();
		((Graphic)component).color = new Color(1f, 1f, 1f, 0f);
		((Graphic)component).raycastTarget = true;
		GameObject val3 = new GameObject("Content", new Type[3]
		{
			typeof(RectTransform),
			typeof(VerticalLayoutGroup),
			typeof(ContentSizeFitter)
		});
		val3.transform.SetParent(val2.transform, false);
		RectTransform component2 = val3.GetComponent<RectTransform>();
		component2.anchorMin = new Vector2(0f, 1f);
		component2.anchorMax = new Vector2(1f, 1f);
		component2.pivot = new Vector2(0.5f, 1f);
		component2.sizeDelta = Vector2.zero;
		VerticalLayoutGroup component3 = val3.GetComponent<VerticalLayoutGroup>();
		((HorizontalOrVerticalLayoutGroup)component3).childForceExpandWidth = true;
		((HorizontalOrVerticalLayoutGroup)component3).childForceExpandHeight = false;
		((HorizontalOrVerticalLayoutGroup)component3).childControlWidth = true;
		((HorizontalOrVerticalLayoutGroup)component3).childControlHeight = true;
		((HorizontalOrVerticalLayoutGroup)component3).spacing = _gwH * 0.004f;
		((LayoutGroup)component3).padding = new RectOffset(0, 0, Mathf.RoundToInt(_gwH * 0.008f), Mathf.RoundToInt(_gwH * 0.01f));
		val3.GetComponent<ContentSizeFitter>().verticalFit = (ContentSizeFitter.FitMode)2;
		ScrollRect component4 = val.GetComponent<ScrollRect>();
		component4.viewport = val2.GetComponent<RectTransform>();
		component4.content = component2;
		component4.horizontal = false;
		component4.vertical = true;
		component4.movementType = (ScrollRect.MovementType)2;
		component4.scrollSensitivity = _gwH * 0.06f;
		if ((Object)(object)_kit.Scrollbar != (Object)null)
		{
			Transform transform = Object.Instantiate<GameObject>(((Component)_kit.Scrollbar).gameObject, val.transform, false).transform;
			((Component)transform).gameObject.SetActive(true);
			Transform obj = ((transform is RectTransform) ? transform : null);
			((RectTransform)obj).anchorMin = new Vector2(1f, 0f);
			((RectTransform)obj).anchorMax = new Vector2(1f, 1f);
			((RectTransform)obj).pivot = new Vector2(1f, 0.5f);
			((RectTransform)obj).sizeDelta = new Vector2(_gwW * 0.016f, 0f);
			((RectTransform)obj).anchoredPosition = Vector2.zero;
			Scrollbar component5 = ((Component)transform).GetComponent<Scrollbar>();
			if ((Object)(object)component5 != (Object)null)
			{
				component4.verticalScrollbar = component5;
				component4.verticalScrollbarVisibility = (ScrollRect.ScrollbarVisibility)2;
				component4.verticalScrollbarSpacing = 2f;
			}
		}
		_gwScroll = component4;
		_gwContent = val3.transform;
	}

	private void TryOpenGameUi()
	{
		if (!_cfgGameUi.Value)
		{
			return;
		}
		try
		{
			if (_kit == null || (Object)(object)_kit.Hold == (Object)null)
			{
				_kit = GwHarvest(out var error);
				if (_kit == null)
				{
					if (!_gwKitErrorLogged)
					{
						_gwKitErrorLogged = true;
						Logger.LogWarning((object)("Fortifications: using the simple menu, " + error));
					}
					return;
				}
			}
			CloseGameUi();
			GwOpen();
			_gameUiOpen = true;
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Fortifications: the game-style menu could not be built, using the simple menu: " + ex));
			CloseGameUi();
			_kit = null;
		}
	}

	private void CloseGameUi()
	{
		CloseGameUi(animate: false);
	}

	private void CloseGameUi(bool animate)
	{
		if ((Object)(object)_gwRoot != (Object)null)
		{
			if (animate && (Object)(object)_gwGroup != (Object)null)
			{
				if ((Object)(object)_gwDying != (Object)null)
				{
					Object.Destroy((Object)(object)_gwDying);
				}
				_gwDying = _gwRoot;
				_gwDyingGroup = _gwGroup;
				_gwDyingStart = Time.unscaledTime;
				_gwGroup.interactable = false;
				_gwGroup.blocksRaycasts = false;
			}
			else
			{
				Object.Destroy((Object)(object)_gwRoot);
			}
		}
		_gwGroup = null;
		_gwRoot = null;
		_gwRect = null;
		_gwContent = null;
		_gwScroll = null;
		_gwUpdaters.Clear();
		_gameUiOpen = false;
	}

	private void TickGameUiFade()
	{
		float unscaledTime = Time.unscaledTime;
		float num = Mathf.Clamp(_cfgMenuSize.Value, 0.5f, 1.5f);
		if ((Object)(object)_gwRoot != (Object)null && (Object)(object)_gwGroup != (Object)null && (Object)(object)_gwRect != (Object)null)
		{
			float num2 = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((unscaledTime - _gwOpenTime) / 0.2f));
			_gwGroup.alpha = num2;
			((Transform)_gwRect).localScale = Vector3.one * num * (0.94f + 0.06f * num2);
		}
		if ((Object)(object)_gwDying != (Object)null)
		{
			float num3 = Mathf.Clamp01((unscaledTime - _gwDyingStart) / 0.12f);
			if (num3 >= 1f)
			{
				Object.Destroy((Object)(object)_gwDying);
				_gwDying = null;
				_gwDyingGroup = null;
			}
			else if ((Object)(object)_gwDyingGroup != (Object)null)
			{
				_gwDyingGroup.alpha = 1f - Mathf.SmoothStep(0f, 1f, num3);
			}
		}
	}

	private bool GameUiContains(Vector2 screenPoint)
	{
		if ((Object)(object)_gwRect != (Object)null)
		{
			return RectTransformUtility.RectangleContainsScreenPoint(_gwRect, screenPoint, _gwCam);
		}
		return false;
	}

	private void UpdateGameUi()
	{
		if (!_gameUiOpen)
		{
			return;
		}
		if ((Object)(object)_gwRoot == (Object)null)
		{
			_gameUiOpen = false;
			return;
		}
		try
		{
			if (_gwBuiltLang != _langApplied)
			{
				CloseGameUi();
				GwOpen();
				_gameUiOpen = true;
				return;
			}
			if (_gwRebuild)
			{
				GwRebuildContent();
			}
			if (!(Time.unscaledTime >= _gwNextUpdate))
			{
				return;
			}
			_gwNextUpdate = Time.unscaledTime + 0.2f;
			for (int i = 0; i < _gwUpdaters.Count; i++)
			{
				try
				{
					_gwUpdaters[i]();
				}
				catch
				{
				}
			}
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Fortifications menu error: " + ex.Message));
		}
	}

	private void GwRebuildContent()
	{
		_gwRebuild = false;
		if ((Object)(object)_gwContent == (Object)null)
		{
			return;
		}
		for (int num = _gwContent.childCount - 1; num >= 0; num--)
		{
			GameObject gameObject = ((Component)_gwContent.GetChild(num)).gameObject;
			gameObject.SetActive(false);
			Object.Destroy((Object)(object)gameObject);
		}
		_gwUpdaters.Clear();
		switch (_tab)
		{
		case PanelTab.Build:
			GwBuildTab();
			break;
		case PanelTab.Overview:
			GwOverviewTab();
			break;
		case PanelTab.Economy:
			GwEconomyTab();
			break;
		case PanelTab.Balance:
			GwBalanceTab();
			break;
		default:
			GwSettingsTab();
			break;
		}
		GwInfo(() => GwMessage(), muted: false);
		if ((Object)(object)_gwScroll != (Object)null)
		{
			_gwScroll.verticalNormalizedPosition = 1f;
		}
		foreach (Action gwUpdater in _gwUpdaters)
		{
			gwUpdater();
		}
	}

	private string GwMessage()
	{
		if (string.IsNullOrEmpty(_msg) || Time.unscaledTime - _msgTime >= 8f)
		{
			return " ";
		}
		Color32 val = (Color32)(_msgColor);
		return "<color=#" + val.r.ToString("X2") + val.g.ToString("X2") + val.b.ToString("X2") + ">" + _msg + "</color>";
	}

	private Transform GwCloneRow(Transform template)
	{
		Transform transform = Object.Instantiate<GameObject>(((Component)template).gameObject, _gwContent, false).transform;
		((Component)transform).gameObject.SetActive(true);
		GwNoLayout(transform);
		LayoutElement val = ((Component)transform).GetComponent<LayoutElement>();
		if ((Object)(object)val == (Object)null)
		{
			val = ((Component)transform).gameObject.AddComponent<LayoutElement>();
		}
		val.minHeight = _gwRow;
		val.preferredHeight = _gwRow;
		val.flexibleWidth = 1f;
		return transform;
	}

	private void GwSection(string text)
	{
		if ((Object)(object)_kit.SectionRow != (Object)null)
		{
			Component[] array = TmpIn(GwCloneRow(_kit.SectionRow));
			for (int i = 0; i < array.Length; i++)
			{
				GwFont(array[i]);
				TmpSet(array[i], "text", (i == 0) ? text : "");
			}
			if (array.Length != 0)
			{
				TmpFit(array[0], _gwRow * 0.66f);
			}
		}
		else
		{
			GameObject val = new GameObject("Section", new Type[2]
			{
				typeof(RectTransform),
				typeof(LayoutElement)
			});
			val.transform.SetParent(_gwContent, false);
			LayoutElement component = val.GetComponent<LayoutElement>();
			float minHeight = (component.preferredHeight = _gwRow);
			component.minHeight = minHeight;
			component.flexibleWidth = 1f;
			GwNewText(val.transform, "Text", text, _gwRow * 0.42f, "Center", _kit.LightText);
		}
	}

	private void GwInfo(Func<string> text, bool muted)
	{
		GameObject val = new GameObject("Info", new Type[2]
		{
			typeof(RectTransform),
			typeof(LayoutElement)
		});
		val.transform.SetParent(_gwContent, false);
		LayoutElement le = val.GetComponent<LayoutElement>();
		le.flexibleWidth = 1f;
		LayoutElement val2 = le;
		float minHeight = (le.preferredHeight = _gwRow * 0.7f);
		val2.minHeight = minHeight;
		Color color = (Color)(muted ? new Color(_kit.LightText.r, _kit.LightText.g, _kit.LightText.b, 0.78f) : _kit.LightText);
		float size = Mathf.Round(_gwRow * 0.52f);
		Component tmp = GwNewText(val.transform, "Text", "", size, "TopLeft", color);
		GwAnchor(tmp.transform, 0f, 0f, 1f, 1f, _gwW * 0.02f, 2f, (0f - _gwW) * 0.02f, -2f);
		TmpWrap(tmp, wrap: true);
		string last = null;
		Action action = () =>
		{
			string text2 = text() ?? "";
			if (!(text2 == last))
			{
				last = text2;
				TmpSet(tmp, "text", text2);
				float num2 = TmpHeight(tmp, text2, _gwW * 0.84f);
				LayoutElement val3 = le;
				float minHeight2 = (le.preferredHeight = Mathf.Max(_gwRow * 0.7f, num2 + _gwRow * 0.3f));
				val3.minHeight = minHeight2;
			}
		};
		action();
		_gwUpdaters.Add(action);
	}

	private Component GwSetLabel(Transform row, string text, float labelWidth, out Component valueText)
	{
		valueText = null;
		Component val = GwRowLabel(row);
		if ((Object)(object)val == (Object)null)
		{
			return null;
		}
		GwFont(val);
		TmpSet(val, "text", text);
		TmpFit(val, _gwRow * 0.62f);
		if (labelWidth > 0f)
		{
			Transform val2 = GwRowUnder(val.transform, row);
			if ((Object)(object)val2 != (Object)null && (Object)(object)val2 != (Object)(object)row)
			{
				GwAnchor(val2, 0f, 0.06f, labelWidth, 0.94f, 0f, 0f, 0f, 0f);
			}
		}
		Component[] array = TmpIn(row);
		foreach (Component val3 in array)
		{
			if (!((Object)(object)val3 == (Object)(object)val))
			{
				if ((Object)(object)valueText == (Object)null)
				{
					valueText = val3;
				}
				else
				{
					val3.gameObject.SetActive(false);
				}
			}
		}
		return val;
	}

	private void GwToggle(string label, Func<bool> get, Action<bool> set, bool rebuildAfter)
	{
		Transform val = GwCloneRow(_kit.ToggleRow);
		GwSetLabel(val, label, 0.78f, out var valueText);
		if ((Object)(object)valueText != (Object)null)
		{
			valueText.gameObject.SetActive(false);
		}
		Toggle componentInChildren = ((Component)val).GetComponentInChildren<Toggle>(true);
		if ((Object)(object)componentInChildren == (Object)null)
		{
			return;
		}
		componentInChildren.group = null;
		componentInChildren.onValueChanged = new Toggle.ToggleEvent();
		componentInChildren.SetIsOnWithoutNotify(get());
		((UnityEvent<bool>)(object)componentInChildren.onValueChanged).AddListener((UnityAction<bool>)((bool on) =>
		{
			try
			{
				set(on);
				if (rebuildAfter)
				{
					_gwRebuild = true;
				}
			}
			catch (Exception ex)
			{
				Logger.LogWarning((object)("Fortifications toggle error: " + ex.Message));
			}
		}));
	}

	private void GwSlider(string label, float min, float max, bool whole, bool curve, Func<float> get, Action<float> set, Func<float, string> format)
	{
		Transform val = GwCloneRow(_kit.SliderRow);
		GwSetLabel(val, label, 0f, out var valueText);
		Slider componentInChildren = ((Component)val).GetComponentInChildren<Slider>(true);
		if ((Object)(object)componentInChildren == (Object)null)
		{
			return;
		}
		if ((Object)(object)valueText == (Object)null)
		{
			Transform val2 = GwRowUnder(((Component)componentInChildren).transform, val);
			if ((Object)(object)val2 != (Object)null && (Object)(object)val2 != (Object)(object)val)
			{
				GwAnchor(val2, 0.43f, 0.18f, 0.79f, 0.82f, 0f, 0f, 0f, 0f);
			}
			GameObject val3 = new GameObject("ValueBox", new Type[2]
			{
				typeof(RectTransform),
				typeof(Image)
			});
			val3.transform.SetParent(val, false);
			GwAnchor(val3.transform, 0.81f, 0.08f, 1f, 0.92f, 0f, 0f, 0f, 0f);
			GwStyleImage(val3.GetComponent<Image>(), _kit.ButtonSprite, new Color(0.13f, 0.07f, 0.09f, 1f));
			((Graphic)val3.GetComponent<Image>()).raycastTarget = false;
			valueText = GwNewText(val3.transform, "Value", "", _gwRow * 0.55f, "Center", _kit.LightText);
			GwAnchor(valueText.transform, 0f, 0f, 1f, 1f, 3f, 1f, -3f, -1f);
		}
		else
		{
			GwFont(valueText);
			TmpSet(valueText, "color", _kit.LightText);
		}
		TmpFit(valueText, _gwRow * 0.58f);
		componentInChildren.wholeNumbers = whole && !curve;
		componentInChildren.minValue = (curve ? 0f : min);
		componentInChildren.maxValue = (curve ? 1f : max);
		float num = get();
		componentInChildren.SetValueWithoutNotify(curve ? Mathf.Sqrt(Mathf.Clamp01(num)) : Mathf.Clamp(num, min, max));
		TmpSet(valueText, "text", format(num));
		componentInChildren.onValueChanged = new Slider.SliderEvent();
		((UnityEvent<float>)(object)componentInChildren.onValueChanged).AddListener((UnityAction<float>)((float v) =>
		{
			try
			{
				float obj = (curve ? (v * v) : v);
				set(obj);
				TmpSet(valueText, "text", format(get()));
			}
			catch (Exception ex)
			{
				Logger.LogWarning((object)("Fortifications slider error: " + ex.Message));
			}
		}));
	}

	private void GwButtons(string[] labels, Action<int> onClick, bool gold)
	{
		GameObject val = new GameObject("Buttons", new Type[3]
		{
			typeof(RectTransform),
			typeof(HorizontalLayoutGroup),
			typeof(LayoutElement)
		});
		val.transform.SetParent(_gwContent, false);
		LayoutElement component = val.GetComponent<LayoutElement>();
		float minHeight = (component.preferredHeight = _gwRow);
		component.minHeight = minHeight;
		component.flexibleWidth = 1f;
		HorizontalLayoutGroup component2 = val.GetComponent<HorizontalLayoutGroup>();
		((HorizontalOrVerticalLayoutGroup)component2).childForceExpandWidth = true;
		((HorizontalOrVerticalLayoutGroup)component2).childForceExpandHeight = true;
		((HorizontalOrVerticalLayoutGroup)component2).childControlWidth = true;
		((HorizontalOrVerticalLayoutGroup)component2).childControlHeight = true;
		((HorizontalOrVerticalLayoutGroup)component2).spacing = _gwW * 0.012f;
		for (int i = 0; i < labels.Length; i++)
		{
			int index = i;
			GwNewButton(val.transform, labels[i], () =>
			{
				onClick(index);
			}, _gwRow * 0.56f).GetComponent<LayoutElement>().flexibleWidth = 1f;
		}
	}

	private void GwButtonRow(Func<string> text, Action onClick)
	{
		GameObject val = new GameObject("Button", new Type[2]
		{
			typeof(RectTransform),
			typeof(LayoutElement)
		});
		val.transform.SetParent(_gwContent, false);
		LayoutElement component = val.GetComponent<LayoutElement>();
		float minHeight = (component.preferredHeight = _gwRow);
		component.minHeight = minHeight;
		component.flexibleWidth = 1f;
		GameObject val2 = GwNewButton(val.transform, "", onClick, _gwRow * 0.56f);
		GwStretch(val2.transform);
		Component label = ((TmpIn(val2.transform).Length != 0) ? TmpIn(val2.transform)[0] : null);
		string last = null;
		Action action = () =>
		{
			string text2 = text();
			if (!(text2 == last))
			{
				last = text2;
				TmpSet(label, "text", text2);
			}
		};
		action();
		_gwUpdaters.Add(action);
	}

	private void GwChoice(string[] labels, Func<int> get, Action<int> select)
	{
		GameObject val = new GameObject("Choice", new Type[3]
		{
			typeof(RectTransform),
			typeof(HorizontalLayoutGroup),
			typeof(LayoutElement)
		});
		val.transform.SetParent(_gwContent, false);
		LayoutElement component = val.GetComponent<LayoutElement>();
		float minHeight = (component.preferredHeight = _gwRow);
		component.minHeight = minHeight;
		component.flexibleWidth = 1f;
		HorizontalLayoutGroup component2 = val.GetComponent<HorizontalLayoutGroup>();
		((HorizontalOrVerticalLayoutGroup)component2).childForceExpandWidth = true;
		((HorizontalOrVerticalLayoutGroup)component2).childForceExpandHeight = true;
		((HorizontalOrVerticalLayoutGroup)component2).childControlWidth = true;
		((HorizontalOrVerticalLayoutGroup)component2).childControlHeight = true;
		((HorizontalOrVerticalLayoutGroup)component2).spacing = _gwW * 0.008f;
		ToggleGroup val2 = val.AddComponent<ToggleGroup>();
		val2.allowSwitchOff = false;
		int selected = get();
		List<Toggle> list = new List<Toggle>();
		for (int i = 0; i < labels.Length; i++)
		{
			int index = i;
			if ((Object)(object)_kit.TabToggle != (Object)null)
			{
				Transform transform = Object.Instantiate<GameObject>(((Component)_kit.TabToggle).gameObject, val.transform, false).transform;
				((Component)transform).gameObject.SetActive(true);
				GwEqualWidth(transform);
				Component[] array = TmpIn(transform);
				for (int j = 0; j < array.Length; j++)
				{
					GwFont(array[j]);
					TmpSet(array[j], "text", (j == 0) ? labels[i] : "");
					TmpFit(array[j], _gwRow * 0.56f);
				}
				Toggle componentInChildren = ((Component)transform).GetComponentInChildren<Toggle>(true);
				if ((Object)(object)componentInChildren == (Object)null)
				{
					continue;
				}
				componentInChildren.onValueChanged = new Toggle.ToggleEvent();
				list.Add(componentInChildren);
				((UnityEvent<bool>)(object)componentInChildren.onValueChanged).AddListener((UnityAction<bool>)((bool on) =>
				{
					if (!on)
					{
						return;
					}
					try
					{
						select(index);
					}
					catch (Exception ex)
					{
						Logger.LogWarning((object)("Fortifications choice error: " + ex.Message));
					}
				}));
			}
			else
			{
				GwNewButton(val.transform, labels[i], () =>
				{
					select(index);
				}, _gwRow * 0.54f).GetComponent<LayoutElement>().flexibleWidth = 1f;
			}
		}
		GwSetupToggles(list, selected, val2);
	}

	private static void S(string key, string ru, string en, string es, string de, string fr, string zh)
	{
		Strings[key] = new string[6] { ru, en, es, de, fr, zh };
	}

	private static string T(string key)
	{
		if (!Strings.TryGetValue(key, out var value))
		{
			return key;
		}
		string text = value[_lang];
		if (string.IsNullOrEmpty(text))
		{
			text = value[1];
		}
		return text ?? key;
	}

	private static string TF(string key, params object[] args)
	{
		try
		{
			return string.Format(T(key), args);
		}
		catch
		{
			return T(key);
		}
	}

	private static string LevelName(int level)
	{
		return T("lvl" + Mathf.Clamp(level, 0, 10));
	}

	private static string LevelHint(int level)
	{
		return T("hint" + Mathf.Clamp(level, 0, 10));
	}

	private static string DefaultLanguage()
	{
		SystemLanguage systemLanguage = Application.systemLanguage;
		if ((int)systemLanguage <= 15)
		{
			if ((int)systemLanguage == 6)
			{
				goto IL_0046;
			}
			if ((int)systemLanguage == 14)
			{
				return "fr";
			}
			if ((int)systemLanguage == 15)
			{
				return "de";
			}
		}
		else
		{
			if ((int)systemLanguage == 30)
			{
				return "ru";
			}
			if ((int)systemLanguage == 34)
			{
				return "es";
			}
			if ((int)systemLanguage == 40 || (int)systemLanguage == 41)
			{
				goto IL_0046;
			}
		}
		return "en";
		IL_0046:
		return "zh";
	}

	private static int IndexOfLang(string code)
	{
		for (int i = 0; i < LangCodes.Length; i++)
		{
			if (LangCodes[i] == code)
			{
				return i;
			}
		}
		return 1;
	}

	private void ApplyLanguage()
	{
		string text = ((_cfgLang != null) ? _cfgLang.Value : "en");
		_lang = IndexOfLang(text);
		_langApplied = text;
	}

	private void SetLanguage(int index)
	{
		index = Mathf.Clamp(index, 0, LangCodes.Length - 1);
		_lang = index;
		_langApplied = LangCodes[index];
		if (_cfgLang != null)
		{
			_cfgLang.Value = LangCodes[index];
		}
	}

	static Plugin()
	{
		LeakDefault = new float[11]
		{
			1f, 0.78f, 0.66f, 0.56f, 0.47f, 0.39f, 0.31f, 0.23f, 0.15f, 0.08f,
			0.02f
		};
		LeakLive = new float[11]
		{
			1f, 0.78f, 0.66f, 0.56f, 0.47f, 0.39f, 0.31f, 0.23f, 0.15f, 0.08f,
			0.02f
		};
		_bonusPerLevel = 0.5f;
		_removeOnCapture = true;
		_wearRate = 1f;
		LevelRamp = new Color32[11]
		{
			new Color32((byte)120, (byte)130, (byte)145, byte.MaxValue),
			new Color32((byte)91, (byte)192, (byte)235, byte.MaxValue),
			new Color32((byte)79, (byte)201, (byte)176, byte.MaxValue),
			new Color32((byte)123, (byte)214, (byte)107, byte.MaxValue),
			new Color32((byte)181, (byte)222, (byte)75, byte.MaxValue),
			new Color32((byte)242, (byte)209, (byte)74, byte.MaxValue),
			new Color32((byte)245, (byte)168, (byte)62, byte.MaxValue),
			new Color32((byte)242, (byte)123, (byte)58, byte.MaxValue),
			new Color32((byte)236, (byte)78, (byte)78, byte.MaxValue),
			new Color32((byte)211, (byte)63, (byte)143, byte.MaxValue),
			new Color32((byte)160, (byte)75, (byte)224, byte.MaxValue)
		};
		RngLock = new object();
		Rng = new Random(Environment.TickCount);
		CostCum = new int[11]
		{
			0, 1, 2, 4, 6, 9, 13, 19, 28, 42,
			65
		};
		_costScaleLive = 1f;
		GwTabs = new PanelTab[5]
		{
			PanelTab.Build,
			PanelTab.Overview,
			PanelTab.Economy,
			PanelTab.Balance,
			PanelTab.Settings
		};
		GwTabKeys = new string[5] { "tabBuild", "tabOverview", "tabEconomy", "tabBalance", "tabSettings" };
		TmpProps = new Dictionary<string, PropertyInfo>();
		LangCodes = new string[6] { "ru", "en", "es", "de", "fr", "zh" };
		LangLabels = new string[6] { "Русский", "English", "Español", "Deutsch", "Français", "中文" };
		LangShort = new string[6] { "RU", "EN", "ES", "DE", "FR", "中文" };
		Strings = new Dictionary<string, string[]>();
		_langApplied = "";
		MsgOk = new Color(0.55f, 0.92f, 0.62f);
		MsgWarn = new Color(0.98f, 0.8f, 0.38f);
		MsgBad = new Color(0.98f, 0.48f, 0.45f);
		Gold = new Color(0.878f, 0.694f, 0.263f, 1f);
		GoldLight = new Color(1f, 0.85f, 0.52f, 1f);
		GoldHover = new Color(1f, 0.79f, 0.4f, 1f);
		GoldDark = new Color(0.6f, 0.45f, 0.18f, 1f);
		TextMain = new Color(0.93f, 0.95f, 0.98f, 1f);
		TextMuted = new Color(0.62f, 0.7f, 0.82f, 1f);
		TextOnGold = new Color(0.1f, 0.07f, 0.02f, 1f);
		CardBase = new Color(0.1f, 0.14f, 0.25f, 1f);
		DangerRed = new Color(0.86f, 0.32f, 0.32f, 1f);
		BalancePresets = new float[4][]
		{
			new float[11]
			{
				1f, 0.9f, 0.82f, 0.74f, 0.66f, 0.58f, 0.5f, 0.42f, 0.34f, 0.26f,
				0.18f
			},
			new float[11]
			{
				1f, 0.78f, 0.66f, 0.56f, 0.47f, 0.39f, 0.31f, 0.23f, 0.15f, 0.08f,
				0.02f
			},
			new float[11]
			{
				1f, 0.65f, 0.5f, 0.38f, 0.28f, 0.2f, 0.13f, 0.08f, 0.04f, 0.02f,
				0.005f
			},
			new float[11]
			{
				1f, 0.4f, 0.25f, 0.15f, 0.08f, 0.04f, 0.02f, 0.01f, 0.005f, 0.002f,
				0.0005f
			}
		};
		PresetKeys = new string[4] { "presetSoft", "presetBalanced", "presetHard", "presetMax" };
		string[][] array = new string[11][]
		{
			new string[6] { "Без укреплений", "No fortifications", "Sin fortificaciones", "Keine Befestigung", "Aucune fortification", "无防御工事" },
			new string[6] { "Заграждения", "Barricades", "Barricadas", "Barrikaden", "Barricades", "路障" },
			new string[6] { "Окопы", "Trenches", "Trincheras", "Schützengräben", "Tranchées", "战壕" },
			new string[6] { "Полевые укрепления", "Field fortifications", "Fortificaciones de campaña", "Feldbefestigungen", "Fortifications de campagne", "野战工事" },
			new string[6] { "Бетонные доты", "Concrete bunkers", "Búnkeres de hormigón", "Betonbunker", "Blockhaus en béton", "混凝土碉堡" },
			new string[6] { "Укреплённый район", "Fortified zone", "Zona fortificada", "Befestigter Raum", "Zone fortifiée", "防御地带" },
			new string[6] { "Линия обороны", "Defensive line", "Línea defensiva", "Verteidigungslinie", "Ligne de défense", "防线" },
			new string[6] { "Крепостной рубеж", "Fortress line", "Línea de fortalezas", "Festungsgürtel", "Ligne de forteresses", "要塞防线" },
			new string[6] { "Эшелонированная оборона", "Defense in depth", "Defensa en profundidad", "Tiefengestaffelte Verteidigung", "Défense en profondeur", "纵深防御" },
			new string[6] { "Бастионы", "Bastions", "Baluartes", "Bastionen", "Bastions", "棱堡" },
			new string[6] { "Неприступная цитадель", "Impregnable citadel", "Ciudadela inexpugnable", "Uneinnehmbare Zitadelle", "Citadelle imprenable", "坚不可摧的城塞" }
		};
		string[][] array2 = new string[11][]
		{
			new string[6] { "Снимает укрепления с территории.", "Removes fortifications from the territory.", "Elimina las fortificaciones del territorio.", "Entfernt die Befestigungen vom Gebiet.", "Retire les fortifications du territoire.", "拆除该地区的防御工事。" },
			new string[6] { "Слегка замедляет продвижение врага.", "Slightly slows the enemy advance.", "Frena ligeramente el avance enemigo.", "Bremst den feindlichen Vormarsch leicht.", "Ralentit légèrement l'avancée ennemie.", "略微拖慢敌军推进。" },
			new string[6] { "Враг теряет время на каждом рубеже.", "The enemy loses time at every line.", "El enemigo pierde tiempo en cada línea.", "Der Feind verliert an jeder Linie Zeit.", "L'ennemi perd du temps à chaque ligne.", "敌人在每道防线都会浪费时间。" },
			new string[6] { "Заметное препятствие для наступления.", "A noticeable obstacle to any offensive.", "Un obstáculo notable para la ofensiva.", "Ein spürbares Hindernis für Offensiven.", "Un obstacle notable pour toute offensive.", "对进攻造成明显阻碍。" },
			new string[6] { "Прорыв требует серьёзных усилий.", "A breakthrough takes serious effort.", "Romper la línea exige un gran esfuerzo.", "Ein Durchbruch erfordert große Anstrengungen.", "Une percée demande de gros efforts.", "突破需要付出巨大努力。" },
			new string[6] { "Наступать здесь тяжело и долго.", "Attacking here is slow and hard.", "Atacar aquí es lento y difícil.", "Angriffe sind hier langsam und schwer.", "Attaquer ici est lent et difficile.", "在此进攻缓慢而艰难。" },
			new string[6] { "Прорыв крайне затруднён.", "A breakthrough is extremely difficult.", "Abrir una brecha es extremadamente difícil.", "Ein Durchbruch ist äußerst schwierig.", "Une percée est extrêmement difficile.", "突破极其困难。" },
			new string[6] { "Почти неприступный рубеж.", "An almost impregnable line.", "Una línea casi inexpugnable.", "Eine fast uneinnehmbare Linie.", "Une ligne presque imprenable.", "几乎坚不可摧的防线。" },
			new string[6] { "Враг будет увязать здесь месяцами.", "The enemy will bog down here for months.", "El enemigo se atascará aquí durante meses.", "Der Feind bleibt hier monatelang stecken.", "L'ennemi s'enlisera ici pendant des mois.", "敌人会在此陷入数月。" },
			new string[6] { "Практически непреодолимо.", "Practically impassable.", "Prácticamente infranqueable.", "Praktisch unüberwindbar.", "Pratiquement infranchissable.", "几乎无法逾越。" },
			new string[6] { "Прорыв невозможен на практике.", "A breakthrough is impossible in practice.", "En la práctica, es imposible romperla.", "Ein Durchbruch ist praktisch unmöglich.", "Une percée est impossible en pratique.", "实际上不可能突破。" }
		};
		for (int i = 0; i <= 10; i++)
		{
			Strings["lvl" + i] = array[i];
			Strings["hint" + i] = array2[i];
		}
		S("title", "УКРЕПЛЕНИЯ", "FORTIFICATIONS", "FORTIFICACIONES", "BEFESTIGUNGEN", "FORTIFICATIONS", "防御工事");
		S("subtitle", "Рубежи обороны · {0} — скрыть", "Lines of defense · {0} to hide", "Líneas de defensa · {0} para ocultar", "Verteidigungslinien · {0} zum Ausblenden", "Lignes de défense · {0} pour masquer", "防线 · 按 {0} 隐藏");
		S("close", "Закрыть", "Close", "Cerrar", "Schließen", "Fermer", "关闭");
		S("tabBuild", "Строительство", "Build", "Construir", "Bauen", "Construire", "建造");
		S("tabOverview", "Обзор", "Overview", "Resumen", "Übersicht", "Aperçu", "概览");
		S("tabSettings", "Настройки", "Settings", "Ajustes", "Optionen", "Réglages", "设置");
		S("tipNoOwner", "Ничейная территория", "Unclaimed land", "Territorio sin dueño", "Herrenloses Gebiet", "Territoire sans maître", "无主领土");
		S("tipLevel", "Уровень {0} — {1}", "Level {0} — {1}", "Nivel {0} — {1}", "Stufe {0} — {1}", "Niveau {0} — {1}", "{0} 级 — {1}");
		S("tipChance", "Шанс отбить натиск: <b>{0}%</b>", "Chance to repel an attack: <b>{0}%</b>", "Probabilidad de rechazar el ataque: <b>{0}%</b>", "Chance, den Angriff abzuwehren: <b>{0}%</b>", "Chance de repousser l'attaque : <b>{0}%</b>", "击退进攻几率：<b>{0}%</b>");
		S("tipDur", "Прочность: <b>+{0}</b>", "Durability: <b>+{0}</b>", "Resistencia: <b>+{0}</b>", "Haltbarkeit: <b>+{0}</b>", "Solidité : <b>+{0}</b>", "耐久：<b>+{0}</b>");
		S("tipNone", "Нет укреплений", "No fortifications", "Sin fortificaciones", "Keine Befestigung", "Aucune fortification", "无防御工事");
		S("removeChip", "Снести", "Remove", "Quitar", "Abreißen", "Retirer", "拆除");
		S("tilesInfo", "Клеток: {0}", "Tiles: {0}", "Casillas: {0}", "Felder: {0}", "Cases : {0}", "地块：{0}");
		S("tilesFort", "  ·  укреплено: {0}  ·  средний ур. {1}", "  ·  fortified: {0}  ·  avg. level {1}", "  ·  fortificadas: {0}  ·  nivel medio {1}", "  ·  befestigt: {0}  ·  Ø Stufe {1}", "  ·  fortifiées : {0}  ·  niveau moyen {1}", "  ·  已设防：{0}  ·  平均等级 {1}");
		S("tilesNone", "  ·  укреплений нет", "  ·  no fortifications", "  ·  sin fortificaciones", "  ·  keine Befestigungen", "  ·  aucune fortification", "  ·  无防御工事");
		S("noSelCard", "Страна не выбрана. В режиме «Просмотр» кликните по стране на карте — для инструментов «Граница» и «Страна».", "No country selected. In View mode click a country on the map — needed for the Border and Country tools.", "Ningún país seleccionado. En modo Ver, haz clic en un país del mapa; hace falta para las herramientas Frontera y País.", "Kein Land ausgewählt. Klicke im Modus Ansicht auf ein Land – nötig für die Werkzeuge Grenze und Land.", "Aucun pays sélectionné. En mode Vue, cliquez sur un pays de la carte — nécessaire pour les outils Frontière et Pays.", "未选择国家。在“查看”模式下点击地图上的国家，“边境”和“国家”工具需要它。");
		S("secLevel", "УРОВЕНЬ УКРЕПЛЕНИЯ", "FORTIFICATION LEVEL", "NIVEL DE FORTIFICACIÓN", "BEFESTIGUNGSSTUFE", "NIVEAU DE FORTIFICATION", "防御等级");
		S("statChance", "Шанс отбить натиск", "Chance to repel", "Prob. de rechazo", "Abwehrchance", "Chance de repousser", "击退几率");
		S("statDur", "Запас прочности", "Durability bonus", "Resistencia extra", "Haltbarkeitsbonus", "Bonus de solidité", "耐久加成");
		S("secTool", "ИНСТРУМЕНТ", "TOOL", "HERRAMIENTA", "WERKZEUG", "OUTIL", "工具");
		S("toolView", "Просмотр", "View", "Ver", "Ansicht", "Vue", "查看");
		S("toolBrush", "Кисть", "Brush", "Pincel", "Pinsel", "Pinceau", "画笔");
		S("toolBorder", "Граница", "Border", "Frontera", "Grenze", "Frontière", "边境");
		S("toolCountry", "Страна", "Country", "País", "Land", "Pays", "国家");
		S("btnBorderBuild", "Укрепить вдоль границы", "Fortify along the border", "Fortificar la frontera", "Grenze befestigen", "Fortifier la frontière", "加固边境");
		S("btnBorderRemove", "Снести укрепления вдоль границы", "Remove border fortifications", "Quitar fortificaciones fronterizas", "Grenzbefestigungen abreißen", "Retirer les fortifications frontalières", "拆除边境工事");
		S("btnCountryBuild", "Укрепить по всей стране", "Fortify the whole country", "Fortificar todo el país", "Ganzes Land befestigen", "Fortifier tout le pays", "加固整个国家");
		S("btnCountryRemove", "Снести укрепления по всей стране", "Remove fortifications everywhere", "Quitar fortificaciones en todo el país", "Alle Befestigungen im Land abreißen", "Retirer toutes les fortifications du pays", "拆除全国工事");
		S("countryClear", "Снести все укрепления страны", "Remove all fortifications of the country", "Quitar todas las fortificaciones del país", "Alle Befestigungen des Landes abreißen", "Retirer toutes les fortifications du pays", "拆除该国所有工事");
		S("hintView", "Клики по карте работают как обычно — выбирайте страны. Наведите курсор на клетку, чтобы увидеть уровень укреплений. Цветные области на карте — укреплённые территории; чем теплее цвет, тем выше уровень.", "Map clicks work as usual — select countries. Hover over a tile to see its fortification level. Colored areas on the map are fortified territory; the warmer the color, the higher the level.", "Los clics en el mapa funcionan como siempre: selecciona países. Pasa el cursor sobre una casilla para ver su nivel. Las zonas de color son territorio fortificado; cuanto más cálido el color, mayor el nivel.", "Klicks auf die Karte funktionieren wie gewohnt – wähle Länder aus. Fahre über ein Feld, um seine Stufe zu sehen. Farbige Bereiche sind befestigtes Gebiet; je wärmer die Farbe, desto höher die Stufe.", "Les clics sur la carte fonctionnent comme d'habitude : sélectionnez des pays. Survolez une case pour voir son niveau. Les zones colorées sont fortifiées ; plus la couleur est chaude, plus le niveau est élevé.", "地图点击照常使用——选择国家。将光标移到地块上可查看其防御等级。地图上的彩色区域是已设防地区，颜色越暖，等级越高。");
		S("brushSize", "Размер кисти", "Brush size", "Tamaño del pincel", "Pinselgröße", "Taille du pinceau", "画笔大小");
		S("cells", "{0} кл.", "{0} tiles", "{0} casillas", "{0} Felder", "{0} cases", "{0} 格");
		S("brushNoSel", "<color=#FAC75A>Страна не выбрана.</color> Переключитесь на «Просмотр», кликните по стране, затем вернитесь к кисти.", "<color=#FAC75A>No country selected.</color> Switch to View, click a country, then come back to the brush.", "<color=#FAC75A>Ningún país seleccionado.</color> Cambia a Ver, haz clic en un país y vuelve al pincel.", "<color=#FAC75A>Kein Land ausgewählt.</color> Wechsle zu Ansicht, klicke auf ein Land und kehre zum Pinsel zurück.", "<color=#FAC75A>Aucun pays sélectionné.</color> Passez en mode Vue, cliquez sur un pays, puis revenez au pinceau.", "<color=#FAC75A>未选择国家。</color>请切换到“查看”，点击一个国家，再回到画笔。");
		S("brushHint", "Зажмите левую кнопку мыши и ведите по карте. Кисть работает только на территории выбранной страны: <b>{0}</b>.", "Hold the left mouse button and drag across the map. The brush only works on the selected country: <b>{0}</b>.", "Mantén pulsado el botón izquierdo y arrastra por el mapa. El pincel solo funciona en el país seleccionado: <b>{0}</b>.", "Linke Maustaste gedrückt halten und über die Karte ziehen. Der Pinsel wirkt nur im ausgewählten Land: <b>{0}</b>.", "Maintenez le bouton gauche et déplacez la souris sur la carte. Le pinceau n'agit que sur le pays sélectionné : <b>{0}</b>.", "按住鼠标左键在地图上拖动。画笔只对所选国家有效：<b>{0}</b>。");
		S("borderDepth", "Глубина рубежа", "Line depth", "Profundidad de la línea", "Linientiefe", "Profondeur de la ligne", "防线深度");
		S("borderEnemies", "Только границы с воюющими странами", "Only borders with countries at war", "Solo fronteras con países en guerra", "Nur Grenzen zu kriegführenden Ländern", "Seulement les frontières avec des pays en guerre", "仅限与交战国的边境");
		S("borderHint", "Укрепляет клетки выбранной страны вдоль всех её границ, на заданную глубину.", "Fortifies the selected country's tiles along all its borders, to the chosen depth.", "Fortifica las casillas del país seleccionado a lo largo de todas sus fronteras, hasta la profundidad elegida.", "Befestigt die Felder des gewählten Landes entlang aller Grenzen bis zur gewählten Tiefe.", "Fortifie les cases du pays sélectionné le long de toutes ses frontières, jusqu'à la profondeur choisie.", "沿所选国家的所有边境，按设定深度加固其地块。");
		S("countryHint", "Применяет выбранный уровень ко всем клеткам выбранной страны.", "Applies the chosen level to every tile of the selected country.", "Aplica el nivel elegido a todas las casillas del país seleccionado.", "Wendet die gewählte Stufe auf alle Felder des gewählten Landes an.", "Applique le niveau choisi à toutes les cases du pays sélectionné.", "将所选等级应用到所选国家的所有地块。");
		S("undo", "Отменить действие", "Undo", "Deshacer", "Rückgängig", "Annuler", "撤销");
		S("undone", "Последнее действие отменено.", "Last action undone.", "Última acción deshecha.", "Letzte Aktion rückgängig gemacht.", "Dernière action annulée.", "已撤销上一步操作。");
		S("clearAll", "Снести всё в мире", "Remove everything", "Quitar todo", "Alles abreißen", "Tout retirer", "清除全部");
		S("clearSure", "Точно снести всё?", "Really remove all?", "¿Quitar todo?", "Wirklich alles?", "Vraiment tout retirer ?", "确定全部清除？");
		S("cleared", "Все укрепления снесены. Можно отменить действие.", "All fortifications removed. You can undo it.", "Todas las fortificaciones eliminadas. Puedes deshacerlo.", "Alle Befestigungen entfernt. Du kannst es rückgängig machen.", "Toutes les fortifications retirées. Vous pouvez annuler.", "已拆除所有工事，可以撤销。");
		S("needSel", "Сначала выберите страну (инструмент «Просмотр», клик по стране).", "Select a country first (View tool, click a country).", "Primero selecciona un país (herramienta Ver, clic en un país).", "Wähle zuerst ein Land aus (Werkzeug Ansicht, auf ein Land klicken).", "Sélectionnez d'abord un pays (outil Vue, clic sur un pays).", "请先选择国家（“查看”工具，点击国家）。");
		S("needSelBrush", "Сначала выберите страну: инструмент «Просмотр», клик по стране. Укреплять можно только выбранную страну.", "Select a country first: View tool, click a country. Only the selected country can be fortified.", "Primero selecciona un país: herramienta Ver, clic en un país. Solo se puede fortificar el país seleccionado.", "Wähle zuerst ein Land: Werkzeug Ansicht, auf ein Land klicken. Nur das gewählte Land kann befestigt werden.", "Sélectionnez d'abord un pays : outil Vue, clic sur un pays. Seul le pays sélectionné peut être fortifié.", "请先选择国家：使用“查看”工具点击国家。只能加固所选国家。");
		S("borderNothing", "Ничего не изменилось: у страны нет подходящих границ.", "Nothing changed: the country has no suitable borders.", "No cambió nada: el país no tiene fronteras adecuadas.", "Nichts geändert: das Land hat keine passenden Grenzen.", "Rien n'a changé : le pays n'a pas de frontières adaptées.", "没有变化：该国没有合适的边境。");
		S("nothing", "Ничего не изменилось.", "Nothing changed.", "No cambió nada.", "Nichts geändert.", "Rien n'a changé.", "没有变化。");
		S("borderBuilt", "{0}: укреплено клеток на границе — {1}", "{0}: border tiles fortified — {1}", "{0}: casillas fronterizas fortificadas — {1}", "{0}: Grenzfelder befestigt — {1}", "{0} : cases frontalières fortifiées — {1}", "{0}：已加固边境地块 — {1}");
		S("removedFmt", "{0}: снесено укреплений — {1}", "{0}: fortifications removed — {1}", "{0}: fortificaciones eliminadas — {1}", "{0}: Befestigungen abgerissen — {1}", "{0} : fortifications retirées — {1}", "{0}：已拆除工事 — {1}");
		S("countryBuilt", "{0}: укреплено клеток — {1} (уровень {2})", "{0}: tiles fortified — {1} (level {2})", "{0}: casillas fortificadas — {1} (nivel {2})", "{0}: Felder befestigt — {1} (Stufe {2})", "{0} : cases fortifiées — {1} (niveau {2})", "{0}：已加固地块 — {1}（{2} 级）");
		S("brushDone", "Кисть: уровень {0} — изменено клеток: {1}", "Brush: level {0} — tiles changed: {1}", "Pincel: nivel {0} — casillas cambiadas: {1}", "Pinsel: Stufe {0} — Felder geändert: {1}", "Pinceau : niveau {0} — cases modifiées : {1}", "画笔：{0} 级 — 已更改地块：{1}");
		S("brushRemoved", "Кисть: снесено укреплений: {0}", "Brush: fortifications removed: {0}", "Pincel: fortificaciones eliminadas: {0}", "Pinsel: Befestigungen abgerissen: {0}", "Pinceau : fortifications retirées : {0}", "画笔：已拆除工事：{0}");
		S("keyChanged", "Клавиша изменена: {0}", "Hotkey changed: {0}", "Tecla cambiada: {0}", "Taste geändert: {0}", "Touche modifiée : {0}", "快捷键已更改：{0}");
		S("ovTotal", "Укреплённых клеток: <b>{0}</b>", "Fortified tiles: <b>{0}</b>", "Casillas fortificadas: <b>{0}</b>", "Befestigte Felder: <b>{0}</b>", "Cases fortifiées : <b>{0}</b>", "已设防地块：<b>{0}</b>");
		S("ovRepelled", "Отбито вражеских атак: <b>{0}</b>", "Enemy attacks repelled: <b>{0}</b>", "Ataques enemigos rechazados: <b>{0}</b>", "Abgewehrte Feindangriffe: <b>{0}</b>", "Attaques ennemies repoussées : <b>{0}</b>", "已击退敌军进攻：<b>{0}</b>");
		S("secDist", "РАСПРЕДЕЛЕНИЕ ПО УРОВНЯМ", "BY LEVEL", "POR NIVEL", "NACH STUFE", "PAR NIVEAU", "按等级分布");
		S("secLeaders", "ЛИДЕРЫ ОБОРОНЫ", "TOP DEFENDERS", "MEJORES DEFENSORES", "BESTE VERTEIDIGER", "MEILLEURS DÉFENSEURS", "防御领先者");
		S("noForts", "Пока нигде нет укреплений. Откройте вкладку «Строительство».", "No fortifications yet. Open the Build tab.", "Aún no hay fortificaciones. Abre la pestaña Construir.", "Noch keine Befestigungen. Öffne den Tab Bauen.", "Pas encore de fortifications. Ouvrez l'onglet Construire.", "目前还没有工事。请打开“建造”标签页。");
		S("lvShort", "Ур. {0}", "Lv. {0}", "Niv. {0}", "St. {0}", "Niv. {0}", "{0} 级");
		S("countryNum", "Страна #{0}", "Country #{0}", "País #{0}", "Land #{0}", "Pays #{0}", "国家 #{0}");
		S("leaderRow", "{0} кл.  ·  ср. {1}  ·  макс. {2}", "{0} tiles  ·  avg {1}  ·  max {2}", "{0} cas.  ·  media {1}  ·  máx. {2}", "{0} Felder  ·  Ø {1}  ·  max. {2}", "{0} cases  ·  moy. {1}  ·  max {2}", "{0} 格  ·  平均 {1}  ·  最高 {2}");
		S("setLanguage", "Язык", "Language", "Idioma", "Sprache", "Langue", "语言");
		S("setHotkey", "Клавиша показа карты укреплений", "Key to show the fortification map", "Tecla para mostrar el mapa de fortificaciones", "Taste für die Befestigungskarte", "Touche d'affichage de la carte", "显示工事地图的按键");
		S("pressKey", "Нажмите клавишу…", "Press a key…", "Pulsa una tecla…", "Taste drücken …", "Appuyez sur une touche…", "请按键…");
		S("setOpacity", "Непрозрачность слоя укреплений", "Fortification layer opacity", "Opacidad de la capa", "Deckkraft der Ebene", "Opacité de la couche", "工事图层不透明度");
		S("setScale", "Размер панели", "Panel size", "Tamaño del panel", "Panelgröße", "Taille du panneau", "面板大小");
		S("setPulse", "Мягкая пульсация слоя", "Gentle layer pulse", "Pulso suave de la capa", "Sanftes Pulsieren der Ebene", "Pulsation douce de la couche", "图层柔和脉动");
		S("setFlash", "Вспышка, когда укрепление отбивает атаку", "Flash when a fortification repels an attack", "Destello cuando una fortificación rechaza un ataque", "Aufblitzen, wenn eine Befestigung einen Angriff abwehrt", "Éclat quand une fortification repousse une attaque", "工事击退进攻时闪烁");
		S("setTooltip", "Подсказка у курсора", "Tooltip at the cursor", "Información junto al cursor", "Tooltip am Cursor", "Info-bulle près du curseur", "光标旁提示");
		S("setProtect", "Не переключать планы войны Skeptic по этой клавише", "Do not toggle Skeptic's war plans with this key", "No alternar los planes de guerra de Skeptic con esta tecla", "Kriegspläne von Skeptic nicht mit dieser Taste umschalten", "Ne pas basculer les plans de guerre de Skeptic avec cette touche", "不要用此按键切换 Skeptic 的战争计划");
		S("secHow", "КАК ЭТО РАБОТАЕТ", "HOW IT WORKS", "CÓMO FUNCIONA", "SO FUNKTIONIERT ES", "COMMENT ÇA MARCHE", "工作原理");
		S("howText", "Когда враг атакует укреплённую клетку, гарнизон с некоторым шансом отбивает натиск и полностью восстанавливает прочность клетки. Чтобы захватить её, врагу нужно выиграть подряд несколько попыток — чем выше уровень, тем это маловероятнее. На 10 уровне прорыв практически невозможен.", "When an enemy attacks a fortified tile, the garrison has a chance to repel the attack and fully restores the tile's durability. To capture it, the enemy has to win several attempts in a row — the higher the level, the less likely that is. At level 10 a breakthrough is practically impossible.", "Cuando el enemigo ataca una casilla fortificada, la guarnición tiene cierta probabilidad de rechazar el ataque y restaura por completo su resistencia. Para capturarla, el enemigo debe ganar varios intentos seguidos; cuanto mayor el nivel, menos probable. En el nivel 10 romper la línea es prácticamente imposible.", "Greift der Feind ein befestigtes Feld an, wehrt die Garnison den Angriff mit einer gewissen Chance ab und stellt die Haltbarkeit des Feldes vollständig wieder her. Um es zu erobern, muss der Feind mehrere Versuche hintereinander gewinnen – je höher die Stufe, desto unwahrscheinlicher. Auf Stufe 10 ist ein Durchbruch praktisch unmöglich.", "Quand l'ennemi attaque une case fortifiée, la garnison a une chance de repousser l'attaque et restaure entièrement la solidité de la case. Pour la prendre, l'ennemi doit gagner plusieurs tentatives d'affilée — plus le niveau est élevé, moins c'est probable. Au niveau 10, une percée est pratiquement impossible.", "敌人进攻已设防地块时，守军有一定几率击退进攻，并完全恢复该地块的耐久。敌人必须连续赢得多次尝试才能攻占——等级越高，可能性越低。10 级时几乎不可能突破。");
		S("howSave", "Укрепления привязаны к сохранению. Если клетка сменила владельца (мир, восстание), укрепления на ней пропадают.", "Fortifications belong to the save. If a tile changes owner (peace, revolt), its fortifications are lost.", "Las fortificaciones pertenecen a la partida guardada. Si una casilla cambia de dueño (paz, revuelta), pierde sus fortificaciones.", "Befestigungen gehören zum Spielstand. Wechselt ein Feld den Besitzer (Frieden, Aufstand), gehen seine Befestigungen verloren.", "Les fortifications sont liées à la sauvegarde. Si une case change de propriétaire (paix, révolte), ses fortifications disparaissent.", "工事与存档绑定。如果地块易主（和平、叛乱），其上的工事会消失。");
		S("tabBuild", "Стройка", "Build", "Construir", "Bauen", "Construire", "建造");
		S("tabEconomy", "Экономика", "Economy", "Economía", "Wirtschaft", "Économie", "经济");
		S("tabBalance", "Баланс", "Balance", "Balance", "Balance", "Équilibre", "平衡");
		S("tabSettings", "Опции", "Options", "Ajustes", "Optionen", "Réglages", "设置");
		S("toolEraser", "Ластик", "Eraser", "Borrador", "Radierer", "Gomme", "橡皮");
		S("btnBorderBuild", "Укрепить границу", "Fortify border", "Fortificar frontera", "Grenze befestigen", "Fortifier frontière", "加固边境");
		S("btnBorderRemove", "Стереть границу", "Erase border", "Borrar frontera", "Grenze löschen", "Effacer frontière", "擦除边境");
		S("btnCountryBuild", "Укрепить страну", "Fortify country", "Fortificar país", "Land befestigen", "Fortifier le pays", "加固国家");
		S("btnCountryRemove", "Стереть всё", "Erase all", "Borrar todo", "Alles löschen", "Tout effacer", "全部擦除");
		S("goldFmt", "{0} зол.", "{0} gold", "{0} de oro", "{0} Gold", "{0} or", "{0} 金币");
		S("free", "бесплатно", "free", "gratis", "kostenlos", "gratuit", "免费");
		S("statCost", "Цена за клетку", "Cost per tile", "Coste por casilla", "Kosten pro Feld", "Coût par case", "每格造价");
		S("raiseHint", "Укрепления только повышаются до выбранного уровня. Чтобы убрать — «Ластик».", "Fortifications are only raised up to the chosen level. To remove them use the Eraser.", "Las fortificaciones solo suben hasta el nivel elegido. Para quitarlas usa el Borrador.", "Befestigungen werden nur bis zur gewählten Stufe erhöht. Zum Entfernen den Radierer benutzen.", "Les fortifications ne sont relevées que jusqu'au niveau choisi. Pour les retirer, utilisez la Gomme.", "工事只会提升到所选等级。要移除请使用橡皮。");
		S("eraserHint", "Зажмите левую кнопку мыши и ведите по карте, чтобы стереть укрепления выбранной страны: <b>{0}</b>.", "Hold the left mouse button and drag across the map to erase the fortifications of the selected country: <b>{0}</b>.", "Mantén pulsado el botón izquierdo y arrastra por el mapa para borrar las fortificaciones del país seleccionado: <b>{0}</b>.", "Linke Maustaste halten und über die Karte ziehen, um die Befestigungen des gewählten Landes zu löschen: <b>{0}</b>.", "Maintenez le bouton gauche et déplacez la souris pour effacer les fortifications du pays sélectionné : <b>{0}</b>.", "按住鼠标左键在地图上拖动，擦除所选国家的工事：<b>{0}</b>。");
		S("eraserDone", "Ластик: стёрто укреплений: {0}", "Eraser: fortifications erased: {0}", "Borrador: fortificaciones borradas: {0}", "Radierer: Befestigungen gelöscht: {0}", "Gomme : fortifications effacées : {0}", "橡皮：已擦除工事：{0}");
		S("estLine", "Будет укреплено клеток: {0}  ·  цена: {1}", "Tiles to fortify: {0}  ·  price: {1}", "Casillas a fortificar: {0}  ·  precio: {1}", "Zu befestigende Felder: {0}  ·  Preis: {1}", "Cases à fortifier : {0}  ·  prix : {1}", "将加固地块：{0}  ·  价格：{1}");
		S("estNone", "Нечего укреплять: уровень уже достигнут.", "Nothing to fortify: level already reached.", "Nada que fortificar: el nivel ya se alcanzó.", "Nichts zu befestigen: Stufe bereits erreicht.", "Rien à fortifier : niveau déjà atteint.", "无需加固：已达到该等级。");
		S("estShort", "не хватит золота", "not enough gold", "falta oro", "zu wenig Gold", "or insuffisant", "金币不足");
		S("noMoney", "Не хватает золота в казне страны.", "Not enough gold in the country's treasury.", "No hay suficiente oro en el tesoro del país.", "Nicht genug Gold in der Staatskasse.", "Pas assez d'or dans le trésor du pays.", "该国国库金币不足。");
		S("spentSuffix", "потрачено {0}", "spent {0}", "gastado {0}", "ausgegeben {0}", "dépensé {0}", "花费 {0}");
		S("moneyShort", "не хватило золота для {0} кл.", "not enough gold for {0} tiles", "falta oro para {0} casillas", "Gold fehlte für {0} Felder", "or insuffisant pour {0} cases", "{0} 格金币不足");
		S("tipBrush", "Кисть: {0} кл. · {1}", "Brush: {0} tiles · {1}", "Pincel: {0} casillas · {1}", "Pinsel: {0} Felder · {1}", "Pinceau : {0} cases · {1}", "画笔：{0} 格 · {1}");
		S("tipErase", "Ластик: {0} кл.", "Eraser: {0} tiles", "Borrador: {0} casillas", "Radierer: {0} Felder", "Gomme : {0} cases", "橡皮：{0} 格");
		S("legTitle", "Укрепления: цвет = уровень", "Fortifications: color = level", "Fortificaciones: color = nivel", "Befestigungen: Farbe = Stufe", "Fortifications : couleur = niveau", "工事：颜色 = 等级");
		S("setLegend", "Легенда уровней на карте", "Level legend on the map", "Leyenda de niveles en el mapa", "Stufenlegende auf der Karte", "Légende des niveaux sur la carte", "地图上的等级图例");
		S("ovMaint", "Обслуживание в месяц: <b>{0}</b>", "Upkeep per month: <b>{0}</b>", "Mantenimiento al mes: <b>{0}</b>", "Unterhalt pro Monat: <b>{0}</b>", "Entretien par mois : <b>{0}</b>", "每月维护费：<b>{0}</b>");
		S("aiStats", "ИИ построил клеток: <b>{0}</b>  ·  потратил: <b>{1}</b>", "AI built tiles: <b>{0}</b>  ·  spent: <b>{1}</b>", "La IA construyó casillas: <b>{0}</b>  ·  gastó: <b>{1}</b>", "KI baute Felder: <b>{0}</b>  ·  ausgegeben: <b>{1}</b>", "L'IA a construit des cases : <b>{0}</b>  ·  dépensé : <b>{1}</b>", "AI 已建地块：<b>{0}</b>  ·  已花费：<b>{1}</b>");
		S("ecoNoSel", "Выберите страну в режиме «Просмотр», чтобы увидеть её казну.", "Select a country in View mode to see its treasury.", "Selecciona un país en modo Ver para ver su tesoro.", "Wähle im Modus Ansicht ein Land, um seine Staatskasse zu sehen.", "Sélectionnez un pays en mode Vue pour voir son trésor.", "在“查看”模式下选择国家以查看其国库。");
		S("ecoIncome", "Доход за игровой цикл: {0}", "Income per game cycle: {0}", "Ingresos por ciclo de juego: {0}", "Einkommen pro Spielzyklus: {0}", "Revenu par cycle de jeu : {0}", "每个游戏周期收入：{0}");
		S("ecoMaintMonthly", "Обслуживание укреплений: ~{0} в месяц", "Fortification upkeep: ~{0} per month", "Mantenimiento de fortificaciones: ~{0} al mes", "Unterhalt der Befestigungen: ~{0} pro Monat", "Entretien des fortifications : ~{0} par mois", "工事维护费：约 {0} / 月");
		S("secEconomy", "ЭКОНОМИКА", "ECONOMY", "ECONOMÍA", "WIRTSCHAFT", "ÉCONOMIE", "经济");
		S("setCharge", "Списывать золото за строительство", "Charge gold for building", "Cobrar oro por construir", "Gold für den Bau abziehen", "Débiter de l'or pour construire", "建造时扣除金币");
		S("setMaint", "Обслуживание укреплений (раз в месяц)", "Fortification upkeep (monthly)", "Mantenimiento de fortificaciones (mensual)", "Unterhalt der Befestigungen (monatlich)", "Entretien des fortifications (mensuel)", "工事维护费（每月）");
		S("setAi", "ИИ сам строит укрепления", "AI builds fortifications itself", "La IA construye fortificaciones sola", "Die KI baut selbst Befestigungen", "L'IA construit elle-même des fortifications", "AI 自行建造工事");
		S("aiNeedsCharge", "Работает только при включённом списании золота.", "Works only while charging gold is on.", "Solo funciona con el cobro de oro activado.", "Funktioniert nur bei aktivem Goldabzug.", "Ne fonctionne que si le débit d'or est activé.", "仅在启用扣除金币时有效。");
		S("setCostScale", "Множитель цен", "Price multiplier", "Multiplicador de precios", "Preisfaktor", "Multiplicateur de prix", "价格倍率");
		S("secCosts", "ЦЕНЫ ПО УРОВНЯМ", "PRICES BY LEVEL", "PRECIOS POR NIVEL", "PREISE NACH STUFE", "PRIX PAR NIVEAU", "各等级价格");
		S("ecoColCost", "Клетка", "Tile", "Casilla", "Feld", "Case", "地块");
		S("ecoColStep", "Апгрейд", "Upgrade", "Mejora", "Ausbau", "Amélior.", "升级");
		S("ecoColUpkeep", "Содерж./100 кл.", "Upkeep/100", "Mant./100", "Unterh./100", "Entret./100", "维护/100格");
		S("costLegend", "Цена клетки целиком · доплата за уровень · обслуживание за 100 клеток в месяц.", "Total tile price · extra for the level · upkeep per 100 tiles per month.", "Precio total de la casilla · extra por nivel · mantenimiento por 100 casillas al mes.", "Gesamtpreis des Feldes · Aufpreis pro Stufe · Unterhalt pro 100 Felder und Monat.", "Prix total de la case · supplément par niveau · entretien pour 100 cases par mois.", "地块总价 · 每级加价 · 每100格每月维护费。");
		S("maintHow", "Обслуживание: раз в игровой месяц с каждой страны списывается плата за её укрепления (больше клеток и выше уровень — дороже). Если золота не хватает, часть укреплений приходит в негодность.", "Upkeep: once per in-game month every country pays for its fortifications (more tiles and higher levels cost more). If the gold runs out, part of the fortifications falls into disrepair.", "Mantenimiento: una vez por mes de juego cada país paga por sus fortificaciones (más casillas y niveles más altos cuestan más). Si falta oro, parte de las fortificaciones se deteriora.", "Unterhalt: einmal pro Spielmonat zahlt jedes Land für seine Befestigungen (mehr Felder und höhere Stufen kosten mehr). Fehlt das Gold, verfällt ein Teil der Befestigungen.", "Entretien : une fois par mois de jeu, chaque pays paie pour ses fortifications (plus de cases et de niveaux élevés coûtent plus cher). Sans or, une partie des fortifications se dégrade.", "维护：每个游戏月，每个国家为其工事付费（地块越多、等级越高越贵）。金币不足时，部分工事会损坏。");
		S("aiHow", "ИИ: каждая страна сама укрепляет свои границы. На войне — чаще и сильнее, в мирное время — скромнее и реже, но тоже строит. Сначала «обдумывает» (пауза), тратит часть казны и оставляет запас, строит в основном слабые укрепления, сильные — редко и мало, и не застраивает всю границу.", "AI: every country fortifies its own borders. At war it builds more often and stronger, in peacetime less and more modestly, but it still builds. It first \"thinks it over\" (a pause), spends part of its treasury and keeps a reserve, builds mostly weak fortifications, strong ones rarely and few, and never fortifies the whole border.", "IA: cada país fortifica sus propias fronteras. En guerra construye más a menudo y más fuerte; en paz, menos y con más modestia, pero también construye. Primero \"lo piensa\" (una pausa), gasta parte del tesoro y guarda una reserva, construye sobre todo fortificaciones débiles, las fuertes rara vez y pocas, y nunca fortifica toda la frontera.", "KI: Jedes Land befestigt seine eigenen Grenzen. Im Krieg baut es öfter und stärker, im Frieden seltener und bescheidener, aber es baut. Es „überlegt“ zuerst (Pause), gibt einen Teil der Staatskasse aus und behält eine Reserve, baut meist schwache Befestigungen, starke selten und wenige, und befestigt nie die ganze Grenze.", "IA : chaque pays fortifie ses propres frontières. En guerre il construit plus souvent et plus fort, en paix moins et plus modestement, mais il construit quand même. Il « réfléchit » d'abord (une pause), dépense une partie du trésor et garde une réserve, construit surtout des fortifications faibles, les fortes rarement et peu, et ne fortifie jamais toute la frontière.", "AI：每个国家都会自行加固自己的边境。战时建造更频繁、更强；和平时期较少、较温和，但同样会建造。它会先“考虑”一段时间，花费国库的一部分并保留储备，主要建造弱工事，强工事少见且数量少，也不会把整条边境都加固。");
		S("secPresets", "ПРЕСЕТЫ ПРОЧНОСТИ", "STRENGTH PRESETS", "PRESETS DE FUERZA", "STÄRKE-VORGABEN", "PRÉRÉGLAGES DE SOLIDITÉ", "强度预设");
		S("presetSoft", "Мягко", "Soft", "Suave", "Leicht", "Doux", "宽松");
		S("presetBalanced", "Баланс", "Balanced", "Equilibrado", "Ausgewogen", "Équilibré", "均衡");
		S("presetHard", "Жёстко", "Hard", "Duro", "Hart", "Dur", "严格");
		S("presetMax", "Неприступно", "Impregnable", "Inexpugnable", "Uneinnehmbar", "Imprenable", "坚不可摧");
		S("secBreakthrough", "ШАНС ПРОРЫВА ПО УРОВНЯМ", "BREAKTHROUGH CHANCE BY LEVEL", "PROBABILIDAD DE RUPTURA POR NIVEL", "DURCHBRUCHCHANCE NACH STUFE", "CHANCE DE PERCÉE PAR NIVEAU", "各等级突破几率");
		S("balHint", "Шанс, что одна вражеская атака пройдёт через укрепление. Меньше — прочнее. Изменения действуют сразу.", "The chance that one enemy attack gets through the fortification. Lower is stronger. Changes apply immediately.", "La probabilidad de que un ataque enemigo atraviese la fortificación. Menos es más fuerte. Los cambios se aplican al instante.", "Die Chance, dass ein feindlicher Angriff die Befestigung durchdringt. Weniger ist stärker. Änderungen wirken sofort.", "La chance qu'une attaque ennemie traverse la fortification. Moins = plus solide. Les changements s'appliquent immédiatement.", "单次敌方进攻突破工事的几率。越低越坚固。修改立即生效。");
		S("balBonus", "Запас прочности за уровень", "Durability per level", "Resistencia por nivel", "Haltbarkeit pro Stufe", "Solidité par niveau", "每级耐久");
		S("balBonusHint", "Сколько дополнительных побед подряд нужно врагу: уровень × это значение.", "How many extra wins in a row the enemy needs: level × this value.", "Cuántas victorias seguidas extra necesita el enemigo: nivel × este valor.", "Wie viele zusätzliche Siege in Folge der Feind braucht: Stufe × dieser Wert.", "Combien de victoires de suite supplémentaires il faut à l'ennemi : niveau × cette valeur.", "敌人需要额外连续获胜的次数：等级 × 该数值。");
		S("tabBuild", "Строить", "Build", "Construir", "Bauen", "Construire", "建造");
		S("tabOverview", "Итоги", "Summary", "Resumen", "Übersicht", "Bilan", "总览");
		S("tabEconomy", "Казна", "Treasury", "Tesoro", "Kasse", "Trésor", "国库");
		S("tabBalance", "Прочность", "Strength", "Fuerza", "Stärke", "Solidité", "强度");
		S("tabSettings", "Настройки", "Settings", "Ajustes", "Optionen", "Réglages", "设置");
		S("toolView", "Выбор", "Select", "Elegir", "Wählen", "Choisir", "选择");
		S("noSelCard", "Страна не выбрана. Инструментом «Выбор» кликните по стране на карте — это нужно для инструментов «Граница» и «Страна».", "No country selected. With the Select tool, click a country on the map — needed for the Border and Country tools.", "Ningún país seleccionado. Con la herramienta Elegir, haz clic en un país del mapa; hace falta para las herramientas Frontera y País.", "Kein Land gewählt. Klicke mit dem Werkzeug Wählen auf ein Land – nötig für die Werkzeuge Grenze und Land.", "Aucun pays choisi. Avec l'outil Choisir, cliquez sur un pays de la carte — nécessaire pour les outils Frontière et Pays.", "未选择国家。请用“选择”工具点击地图上的国家，“边境”和“国家”工具需要它。");
		S("needSel", "Сначала выберите страну: инструмент «Выбор», затем клик по стране.", "Select a country first: Select tool, then click a country.", "Primero elige un país: herramienta Elegir y clic en un país.", "Wähle zuerst ein Land: Werkzeug Wählen, dann auf ein Land klicken.", "Choisissez d'abord un pays : outil Choisir, puis clic sur un pays.", "请先选择国家：使用“选择”工具，然后点击国家。");
		S("needSelBrush", "Сначала выберите страну: инструмент «Выбор», клик по стране. Укреплять можно только выбранную страну.", "Select a country first: Select tool, click a country. Only the selected country can be fortified.", "Primero elige un país: herramienta Elegir, clic en un país. Solo se puede fortificar el país elegido.", "Wähle zuerst ein Land: Werkzeug Wählen, auf ein Land klicken. Nur das gewählte Land kann befestigt werden.", "Choisissez d'abord un pays : outil Choisir, clic sur un pays. Seul le pays choisi peut être fortifié.", "请先选择国家：用“选择”工具点击国家。只能加固所选国家。");
		S("brushNoSel", "<color=#FAC75A>Страна не выбрана.</color> Переключитесь на «Выбор», кликните по стране и вернитесь к кисти.", "<color=#FAC75A>No country selected.</color> Switch to Select, click a country, then come back to the brush.", "<color=#FAC75A>Ningún país elegido.</color> Cambia a Elegir, haz clic en un país y vuelve al pincel.", "<color=#FAC75A>Kein Land gewählt.</color> Wechsle zu Wählen, klicke auf ein Land und kehre zum Pinsel zurück.", "<color=#FAC75A>Aucun pays choisi.</color> Passez à Choisir, cliquez sur un pays, puis revenez au pinceau.", "<color=#FAC75A>未选择国家。</color>请切换到“选择”，点击一个国家，再回到画笔。");
		S("hintView", "Клики по карте работают как обычно — так можно выбрать страну. Наведите курсор на клетку, чтобы увидеть её укрепление. Цветные зоны на карте — укреплённые места; чем теплее цвет, тем выше уровень.", "Map clicks work as usual, so you can pick a country. Hover over a tile to see its fortification. Colored zones on the map are fortified; the warmer the color, the higher the level.", "Los clics en el mapa funcionan como siempre, así puedes elegir un país. Pasa el cursor sobre una casilla para ver su fortificación. Las zonas de color están fortificadas; cuanto más cálido el color, mayor el nivel.", "Klicks auf die Karte funktionieren wie gewohnt, so wählst du ein Land. Fahre über ein Feld, um seine Befestigung zu sehen. Farbige Zonen sind befestigt; je wärmer die Farbe, desto höher die Stufe.", "Les clics sur la carte fonctionnent comme d'habitude : vous pouvez choisir un pays. Survolez une case pour voir sa fortification. Les zones colorées sont fortifiées ; plus la couleur est chaude, plus le niveau est haut.", "地图点击照常使用，可以用来选择国家。把光标移到地块上可查看其工事。地图上的彩色区域是已设防地区，颜色越暖，等级越高。");
		S("ecoNoSel", "Выберите страну инструментом «Выбор», чтобы увидеть её казну.", "Pick a country with the Select tool to see its treasury.", "Elige un país con la herramienta Elegir para ver su tesoro.", "Wähle mit dem Werkzeug Wählen ein Land, um seine Kasse zu sehen.", "Choisissez un pays avec l'outil Choisir pour voir son trésor.", "用“选择”工具选择国家即可查看其国库。");
		S("noForts", "Укреплений пока нет. Откройте вкладку «Строить».", "No fortifications yet. Open the Build tab.", "Aún no hay fortificaciones. Abre la pestaña Construir.", "Noch keine Befestigungen. Öffne den Tab Bauen.", "Pas encore de fortifications. Ouvrez l'onglet Construire.", "目前还没有工事。请打开“建造”标签页。");
		S("secDist", "СКОЛЬКО КЛЕТОК НА КАЖДОМ УРОВНЕ", "TILES ON EACH LEVEL", "CASILLAS EN CADA NIVEL", "FELDER PRO STUFE", "CASES PAR NIVEAU", "各等级地块数");
		S("secLeaders", "У КОГО БОЛЬШЕ ВСЕГО УКРЕПЛЕНИЙ", "MOST FORTIFIED COUNTRIES", "PAÍSES MÁS FORTIFICADOS", "AM STÄRKSTEN BEFESTIGTE LÄNDER", "PAYS LES PLUS FORTIFIÉS", "工事最多的国家");
		S("statChance", "Шанс отбить атаку", "Chance to repel an attack", "Prob. de rechazar el ataque", "Chance, den Angriff abzuwehren", "Chance de repousser l'attaque", "击退进攻几率");
		S("statDur", "Выдержка клетки", "Tile toughness", "Aguante de la casilla", "Standfestigkeit", "Endurance de la case", "地块耐受");
		S("tipChance", "Шанс отбить атаку: <b>{0}%</b>", "Chance to repel an attack: <b>{0}%</b>", "Probabilidad de rechazar el ataque: <b>{0}%</b>", "Chance, den Angriff abzuwehren: <b>{0}%</b>", "Chance de repousser l'attaque : <b>{0}%</b>", "击退进攻几率：<b>{0}%</b>");
		S("tipDur", "Выдержка: <b>+{0}</b>", "Toughness: <b>+{0}</b>", "Aguante: <b>+{0}</b>", "Standfestigkeit: <b>+{0}</b>", "Endurance : <b>+{0}</b>", "耐受：<b>+{0}</b>");
		S("tipIntegrity", "Целостность: <b>{0}%</b>", "Condition: <b>{0}%</b>", "Estado: <b>{0}%</b>", "Zustand: <b>{0}%</b>", "État : <b>{0}%</b>", "完好度：<b>{0}%</b>");
		S("secPresets", "ГОТОВЫЕ НАБОРЫ", "READY-MADE SETS", "CONJUNTOS LISTOS", "FERTIGE SETS", "JEUX PRÊTS", "现成方案");
		S("presetSoft", "Слабые", "Weak", "Débiles", "Schwach", "Faibles", "较弱");
		S("presetBalanced", "Обычные", "Normal", "Normales", "Normal", "Normales", "普通");
		S("presetHard", "Крепкие", "Strong", "Fuertes", "Stark", "Solides", "坚固");
		S("presetMax", "Непробиваемые", "Unbreakable", "Irrompibles", "Unknackbar", "Incassables", "牢不可破");
		S("secBreakthrough", "КАК ЧАСТО ВРАГ ПРОБИВАЕТ УКРЕПЛЕНИЕ", "HOW OFTEN THE ENEMY BREAKS THROUGH", "CON QUÉ FRECUENCIA EL ENEMIGO ROMPE LA DEFENSA", "WIE OFT DER FEIND DURCHBRICHT", "À QUELLE FRÉQUENCE L'ENNEMI PERCE", "敌人多久能突破");
		S("balHint", "Шанс, что одна атака врага пробьёт укрепление. Чем меньше число — тем прочнее. Изменения действуют сразу.", "The chance that a single enemy attack breaks through. The lower the number, the stronger the fortification. Changes apply at once.", "La probabilidad de que un solo ataque enemigo rompa la defensa. Cuanto menor el número, más fuerte. Los cambios se aplican al instante.", "Die Chance, dass ein einzelner Angriff durchbricht. Je kleiner die Zahl, desto stärker die Befestigung. Änderungen wirken sofort.", "La chance qu'une seule attaque ennemie perce. Plus le nombre est petit, plus la fortification est solide. Les changements s'appliquent immédiatement.", "单次敌方进攻突破的几率。数值越小，工事越坚固。修改立即生效。");
		S("balBonus", "Выдержка за каждый уровень", "Toughness per level", "Aguante por nivel", "Standfestigkeit pro Stufe", "Endurance par niveau", "每级耐受");
		S("balBonusHint", "Сколько удачных атак подряд нужно врагу, чтобы взять клетку, сверх обычного: уровень × это число.", "How many extra successful attacks in a row the enemy needs to take a tile: level × this number.", "Cuántos ataques exitosos seguidos extra necesita el enemigo para tomar una casilla: nivel × este número.", "Wie viele zusätzliche erfolgreiche Angriffe in Folge der Feind braucht, um ein Feld zu nehmen: Stufe × diese Zahl.", "Combien d'attaques réussies de suite en plus il faut à l'ennemi pour prendre une case : niveau × ce nombre.", "敌人攻占一个地块需要额外连续成功进攻的次数：等级 × 该数值。");
		S("setCharge", "Платить золотом за постройку", "Pay gold for building", "Pagar oro por construir", "Gold für den Bau bezahlen", "Payer de l'or pour construire", "建造需要付金币");
		S("setMaint", "Платить за содержание каждый месяц", "Pay upkeep every month", "Pagar el mantenimiento cada mes", "Jeden Monat Unterhalt zahlen", "Payer l'entretien chaque mois", "每月支付维护费");
		S("setAi", "Страны сами строят укрепления", "Countries build fortifications themselves", "Los países construyen fortificaciones solos", "Länder bauen selbst Befestigungen", "Les pays construisent eux-mêmes des fortifications", "国家自行建造工事");
		S("setAiRate", "Как часто страны строят", "How often countries build", "Con qué frecuencia construyen los países", "Wie oft Länder bauen", "À quelle fréquence les pays construisent", "国家建造的频率");
		S("rateLow", "редко", "rarely", "pocas veces", "selten", "rarement", "很少");
		S("rateNormal", "обычно", "normal", "normal", "normal", "normal", "一般");
		S("rateHigh", "часто", "often", "a menudo", "oft", "souvent", "经常");
		S("rateMax", "очень часто", "very often", "muy a menudo", "sehr oft", "très souvent", "非常频繁");
		S("setCostScale", "Цены на постройку", "Building prices", "Precios de construcción", "Baupreise", "Prix de construction", "建造价格");
		S("secEconomy", "ДЕНЬГИ", "MONEY", "DINERO", "GELD", "ARGENT", "金钱");
		S("secCosts", "СКОЛЬКО СТОИТ КАЖДЫЙ УРОВЕНЬ", "WHAT EACH LEVEL COSTS", "CUÁNTO CUESTA CADA NIVEL", "WAS JEDE STUFE KOSTET", "COMBIEN COÛTE CHAQUE NIVEAU", "各等级价格");
		S("ecoColCost", "Цена", "Price", "Precio", "Preis", "Prix", "价格");
		S("ecoColStep", "Доплата", "Extra", "Extra", "Aufpreis", "Supplément", "加价");
		S("ecoColUpkeep", "В месяц", "Per month", "Al mes", "Pro Monat", "Par mois", "每月");
		S("costLegend", "Цена — за одну клетку целиком. Доплата — сколько стоит поднять клетку на этот уровень с предыдущего. В месяц — содержание 100 таких клеток.", "Price: one whole tile. Extra: what it costs to raise a tile to this level from the previous one. Per month: upkeep of 100 such tiles.", "Precio: una casilla entera. Extra: lo que cuesta subir una casilla a este nivel desde el anterior. Al mes: mantenimiento de 100 casillas así.", "Preis: ein ganzes Feld. Aufpreis: Kosten, ein Feld von der vorigen auf diese Stufe zu bringen. Pro Monat: Unterhalt für 100 solche Felder.", "Prix : une case entière. Supplément : coût pour monter une case à ce niveau depuis le précédent. Par mois : entretien de 100 cases de ce type.", "价格：整块地块的造价。加价：从上一级升到此级的费用。每月：100 个此等级地块的维护费。");
		S("maintHow", "Раз в игровой месяц каждая страна платит за свои укрепления: чем их больше и чем они выше, тем дороже. Если золота не хватает, часть укреплений приходит в негодность и теряет уровень.", "Once an in-game month every country pays for its fortifications: the more there are and the higher they are, the more it costs. If the gold runs out, some fortifications fall into disrepair and lose a level.", "Una vez por mes de juego cada país paga por sus fortificaciones: cuantas más y más altas, más cuesta. Si falta oro, parte de las fortificaciones se deteriora y pierde un nivel.", "Einmal pro Spielmonat zahlt jedes Land für seine Befestigungen: je mehr und je höher, desto teurer. Fehlt das Gold, verfällt ein Teil der Befestigungen und verliert eine Stufe.", "Une fois par mois de jeu, chaque pays paie pour ses fortifications : plus il y en a et plus elles sont hautes, plus c'est cher. Sans or, une partie se dégrade et perd un niveau.", "每个游戏月，每个国家为其工事付费：数量越多、等级越高，花费越大。金币不足时，部分工事会损坏并降一级。");
		S("aiHow", "Страны сами строят укрепления по своим границам: на войне — чаще, больше и против врага, в мирное время — понемногу. Иногда это целая линия укреплений, иногда несколько точек. Города укрепляют редко, столицу — чуть чаще. Перед стройкой страна «думает» и всегда оставляет часть золота.", "Countries build fortifications along their own borders: at war more often, more and facing the enemy, in peacetime a little at a time. Sometimes it is a whole line, sometimes a few spots. Cities are fortified rarely, the capital a bit more often. Before building, a country takes time to decide and always keeps part of its gold.", "Los países construyen fortificaciones a lo largo de sus fronteras: en guerra con más frecuencia, más y frente al enemigo, en paz poco a poco. A veces es una línea entera, a veces unos puntos. Las ciudades se fortifican pocas veces, la capital algo más. Antes de construir, el país se lo piensa y siempre guarda parte del oro.", "Länder bauen Befestigungen entlang ihrer Grenzen: im Krieg öfter, mehr und gegen den Feind, im Frieden nach und nach. Mal eine ganze Linie, mal einige Punkte. Städte werden selten befestigt, die Hauptstadt etwas öfter. Vor dem Bau überlegt ein Land und behält immer einen Teil des Goldes.", "Les pays construisent des fortifications le long de leurs frontières : en guerre plus souvent, davantage et face à l'ennemi, en paix petit à petit. Parfois une ligne entière, parfois quelques points. Les villes sont rarement fortifiées, la capitale un peu plus souvent. Avant de construire, le pays réfléchit et garde toujours une partie de son or.", "国家沿自己的边境建造工事：战时更频繁、更多且面向敌人，和平时则一点一点建。有时是一整条防线，有时是几个据点。城市很少设防，首都稍多一些。建造前国家会先“考虑”，并始终保留一部分金币。");
		S("aiNeedsCharge", "Нужно включить оплату золотом.", "Turn on paying gold first.", "Activa primero el pago con oro.", "Aktiviere zuerst die Goldzahlung.", "Activez d'abord le paiement en or.", "请先开启金币支付。");
		S("aiStats", "Страны построили: <b>{0}</b> клеток  ·  потратили: <b>{1}</b>  ·  решений: <b>{2}</b>", "Countries built: <b>{0}</b> tiles  ·  spent: <b>{1}</b>  ·  plans: <b>{2}</b>", "Los países construyeron: <b>{0}</b> casillas  ·  gastaron: <b>{1}</b>  ·  planes: <b>{2}</b>", "Länder bauten: <b>{0}</b> Felder  ·  ausgegeben: <b>{1}</b>  ·  Pläne: <b>{2}</b>", "Les pays ont construit : <b>{0}</b> cases  ·  dépensé : <b>{1}</b>  ·  plans : <b>{2}</b>", "国家已建：<b>{0}</b> 格  ·  已花费：<b>{1}</b>  ·  计划：<b>{2}</b> 个");
		S("raiseHint", "Кисть поднимает уровень до выбранного. Повреждённое укрепление она чинит за часть цены. Убрать укрепления можно ластиком.", "The brush raises a tile to the chosen level. A damaged fortification is repaired for part of the price. Use the Eraser to remove fortifications.", "El pincel sube la casilla al nivel elegido. Una fortificación dañada se repara por parte del precio. Para quitar fortificaciones usa el Borrador.", "Der Pinsel hebt ein Feld auf die gewählte Stufe. Eine beschädigte Befestigung wird für einen Teil des Preises repariert. Zum Entfernen den Radierer benutzen.", "Le pinceau relève la case au niveau choisi. Une fortification endommagée est réparée pour une partie du prix. Utilisez la Gomme pour retirer des fortifications.", "画笔会把地块提升到所选等级，损坏的工事只需付部分价格即可修复。要移除工事请用橡皮。");
		S("setPulse", "Мерцание подсветки", "Flickering glow", "Brillo parpadeante", "Flackerndes Leuchten", "Lueur vacillante", "光效闪烁");
		S("setHotkey", "Кнопка открытия меню", "Key that opens the menu", "Tecla para abrir el menú", "Taste zum Öffnen des Menüs", "Touche d'ouverture du menu", "打开菜单的按键");
		S("legTitle", "Цвет = уровень укрепления", "Color = fortification level", "Color = nivel de fortificación", "Farbe = Befestigungsstufe", "Couleur = niveau de fortification", "颜色 = 工事等级");
		S("lvl8", "Глубокая оборона", "Defense in depth", "Defensa en profundidad", "Tiefengestaffelte Verteidigung", "Défense en profondeur", "纵深防御");
		S("secWear", "ПОЛОМКА ОТ АТАК", "DAMAGE FROM ATTACKS", "DAÑO POR ATAQUES", "SCHADEN DURCH ANGRIFFE", "DÉGÂTS DES ATTAQUES", "进攻造成的损坏");
		S("setWear", "Атаки постепенно ломают укрепления", "Attacks slowly break fortifications", "Los ataques rompen poco a poco las fortificaciones", "Angriffe beschädigen Befestigungen nach und nach", "Les attaques abîment peu à peu les fortifications", "进攻会逐渐损坏工事");
		S("setWearRate", "Скорость поломки", "Damage speed", "Velocidad del daño", "Schadensgeschwindigkeit", "Vitesse des dégâts", "损坏速度");
		S("wearHow", "Каждая атака слегка портит укрепление, в которое попала. Чем выше уровень, тем медленнее оно ломается. Повреждённое укрепление хуже держит удар, а когда оно сломается совсем, оно теряет один уровень. Починить можно кистью.", "Every attack slightly damages the fortification it hits. The higher the level, the slower it breaks. A damaged fortification holds worse, and when it breaks completely it loses one level. Repair it with the brush.", "Cada ataque daña un poco la fortificación que golpea. Cuanto mayor el nivel, más despacio se rompe. Una fortificación dañada resiste peor y, al romperse del todo, pierde un nivel. Se repara con el pincel.", "Jeder Angriff beschädigt die getroffene Befestigung ein wenig. Je höher die Stufe, desto langsamer bricht sie. Eine beschädigte Befestigung hält schlechter, und wenn sie ganz bricht, verliert sie eine Stufe. Mit dem Pinsel reparieren.", "Chaque attaque abîme un peu la fortification touchée. Plus le niveau est haut, plus elle se casse lentement. Une fortification abîmée résiste moins bien et, une fois cassée, perd un niveau. On la répare avec le pinceau.", "每次进攻都会稍微损坏被击中的工事。等级越高，损坏越慢。受损的工事防御更差，完全损坏后会降一级。可以用画笔修复。");
		S("rateOff", "не строят", "never", "nunca", "nie", "jamais", "不建造");
		S("refundSuffix", "возвращено {0}", "refunded {0}", "devuelto {0}", "erstattet {0}", "remboursé {0}", "退还 {0}");
		S("setAiLines", "Как часто страны строят рубежи", "How often countries build defense lines", "Con qué frecuencia construyen líneas de defensa", "Wie oft Länder Verteidigungslinien bauen", "À quelle fréquence les pays construisent des lignes de défense", "国家修建防线的频率");
		S("setAiMax", "Насколько сильные укрепления строят страны", "How strong the fortifications countries build are", "Qué tan fuertes son las fortificaciones que construyen", "Wie stark die gebauten Befestigungen sind", "Force des fortifications construites par les pays", "国家建造的工事强度");
		S("setBright", "Яркость свечения", "Glow brightness", "Brillo del resplandor", "Leuchtkraft", "Luminosité de la lueur", "发光亮度");
		S("setRefund", "Возвращать часть золота при сносе", "Give back part of the gold when demolishing", "Devolver parte del oro al demoler", "Beim Abriss einen Teil des Goldes zurückgeben", "Rendre une partie de l'or à la démolition", "拆除时退还部分金币");
		S("setRefundPct", "Сколько золота возвращать", "How much gold to give back", "Cuánto oro devolver", "Wie viel Gold zurückgegeben wird", "Combien d'or rendre", "退还金币比例");
		S("setRemoveOnCapture", "Удалять укрепления при захвате территории", "Destroy fortifications when territory is captured", "Destruir fortificaciones al capturar el territorio", "Befestigungen bei Eroberung zerstören", "Détruire les fortifications lors de la capture du territoire", "占领领土时摧毁工事");
		S("estNone", "Нечего строить: клетки уже укреплены.", "Nothing to build: tiles are already fortified.", "Nada que construir: las casillas ya están fortificadas.", "Nichts zu bauen: die Felder sind schon befestigt.", "Rien à construire : les cases sont déjà fortifiées.", "无需建造：地块已设防。");
		S("raiseHint", "Укрепления нельзя ставить друг на друга: кисть строит только на пустых клетках. Повреждённое укрепление она чинит за часть цены. Чтобы сменить уровень, сначала сотрите старое ластиком.", "Fortifications cannot be stacked: the brush builds only on empty tiles. A damaged fortification is repaired for part of the price. To change a level, erase the old one first with the Eraser.", "Las fortificaciones no se pueden apilar: el pincel solo construye en casillas vacías. Una fortificación dañada se repara por parte del precio. Para cambiar de nivel, borra primero la anterior con el Borrador.", "Befestigungen lassen sich nicht übereinander setzen: der Pinsel baut nur auf leeren Feldern. Eine beschädigte Befestigung wird für einen Teil des Preises repariert. Zum Ändern der Stufe zuerst die alte mit dem Radierer löschen.", "Les fortifications ne peuvent pas être superposées : le pinceau ne construit que sur des cases vides. Une fortification endommagée est réparée pour une partie du prix. Pour changer de niveau, effacez d'abord l'ancienne avec la Gomme.", "工事不能叠放：画笔只能在空地块上建造，受损的工事只需付部分价格即可修复。要更改等级，请先用橡皮擦掉旧的。");
		S("aiHow", "Страны сами строят укрепления вдоль своих границ — только целыми линиями шириной 1–3 клетки, а не отдельными клетками. Страна выбирает один участок границы и достраивает его, продлевая уже построенное, а не прыгает с места на место. На войне строят чаще и против врага, в мирное время — понемногу. Иногда строят длинный рубеж позади фронта. Вокруг столицы и городов бывают укреплённые районы (чуть сильнее, чем на границе). Ненужные одиночные укрепления страна сносит. Перед стройкой страна «думает» и всегда оставляет часть золота.", "Countries build fortifications along their own borders — only as whole lines, 1–3 tiles wide, never as single tiles. A country picks one stretch of border and finishes it, extending what is already built instead of jumping around. At war they build more often and against the enemy, in peacetime a little at a time. Sometimes they build a long defense line behind the front. Around the capital and cities there may be fortified districts (a bit stronger than on the border). Pointless leftover fortifications are demolished. Before building, a country takes time to decide and always keeps part of its gold.", "Los países construyen fortificaciones a lo largo de sus fronteras, solo como líneas completas de 1 a 3 casillas de ancho, nunca casillas sueltas. El país elige un tramo de frontera y lo completa, prolongando lo ya construido en lugar de saltar de un sitio a otro. En guerra construyen más a menudo y frente al enemigo; en paz, poco a poco. A veces levantan una larga línea de defensa detrás del frente. Alrededor de la capital y de las ciudades puede haber distritos fortificados (algo más fuertes que en la frontera). Las fortificaciones sueltas e inútiles se demuelen. Antes de construir, el país se lo piensa y siempre guarda parte del oro.", "Länder bauen Befestigungen entlang ihrer Grenzen – nur als ganze Linien, 1–3 Felder breit, nie als Einzelfelder. Ein Land wählt einen Grenzabschnitt und baut ihn fertig, setzt also Vorhandenes fort, statt hin und her zu springen. Im Krieg bauen sie öfter und gegen den Feind, im Frieden nach und nach. Manchmal entsteht eine lange Verteidigungslinie hinter der Front. Um Hauptstadt und Städte gibt es manchmal befestigte Bezirke (etwas stärker als an der Grenze). Sinnlose übrig gebliebene Befestigungen werden abgerissen. Vor dem Bau überlegt ein Land und behält immer einen Teil des Goldes.", "Les pays construisent des fortifications le long de leurs frontières, uniquement en lignes entières de 1 à 3 cases de large, jamais en cases isolées. Un pays choisit un tronçon de frontière et le termine, en prolongeant l'existant au lieu de sauter d'un endroit à l'autre. En guerre ils construisent plus souvent et face à l'ennemi, en paix petit à petit. Parfois ils bâtissent une longue ligne de défense derrière le front. Autour de la capitale et des villes il peut y avoir des quartiers fortifiés (un peu plus solides qu'à la frontière). Les fortifications isolées et inutiles sont démolies. Avant de construire, le pays réfléchit et garde toujours une partie de son or.", "国家沿自己的边境建造工事，只建成整条的线，宽 1–3 格，绝不单格建造。国家会选定一段边境并把它建完，在已有工事的基础上延伸，而不是到处乱跳。战时更频繁且面向敌人，和平时一点一点建。有时会在前线后方修一条长防线。首都和城市周围可能有设防区（比边境略强）。毫无用处的零散工事会被拆除。建造前国家会先“考虑”，并始终保留一部分金币。");
		S("lvlLabel", "Уровень", "Level", "Nivel", "Stufe", "Niveau", "等级");
		S("setLevelNumbers", "Показывать номер уровня на укреплениях", "Show the level number on fortifications", "Mostrar el número de nivel en las fortificaciones", "Stufennummer auf den Befestigungen anzeigen", "Afficher le numéro de niveau sur les fortifications", "在工事上显示等级数字");
		S("setMapKey", "Кнопка показа укреплений на карте", "Key that shows fortifications on the map", "Tecla para mostrar las fortificaciones en el mapa", "Taste für die Befestigungen auf der Karte", "Touche d'affichage des fortifications sur la carte", "在地图上显示工事的按键");
		S("setGameUi", "Меню в стиле настроек игры", "Menu in the style of the game's settings", "Menú con el estilo de los ajustes del juego", "Menü im Stil der Spieleinstellungen", "Menu dans le style des réglages du jeu", "游戏设置风格的菜单");
		S("setMenuSize", "Размер меню", "Menu size", "Tamaño del menú", "Menügröße", "Taille du menu", "菜单大小");
	}

	private void Say(string text, Color color)
	{
		_msg = text;
		_msgColor = color;
		_msgTime = Time.unscaledTime;
	}

	private void Update()
	{
		if (!_compatBound)
		{
			BindCompat();
		}
		if (_cfgLang.Value != _langApplied)
		{
			ApplyLanguage();
		}
		try
		{
			HandleHotkey();
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Hotkey error: " + ex.Message));
		}
		CheckSession();
		RefreshGrid();
		_uiScale = Mathf.Clamp((float)Screen.height / 1080f, 0.8f, 1.8f) * Mathf.Clamp(_cfgScale.Value, 0.7f, 1.8f);
		if (_needLoad && _grid != null)
		{
			_needLoad = false;
			LoadForts(_loadPath);
		}
		if (_saveNow)
		{
			_saveNow = false;
			if (_bucket.StartsWith("save_", StringComparison.Ordinal))
			{
				PurgeStale();
				WriteForts(FortsPath(_bucket));
				_dirty = false;
			}
		}
		if (_scenarioSavePending)
		{
			_scenarioSavePending = false;
			DataCollection collection = GetCollection();
			string text = ((collection != null) ? (collection.filename ?? "").Trim() : "");
			if (text.Length > 0)
			{
				PurgeStale();
				WriteForts(FortsPath("scenario_" + SafeSegment(text.ToLowerInvariant())));
			}
			else
			{
				Logger.LogWarning((object)"Fortifications: the scenario was saved but its name is unknown, fortifications were not written.");
			}
		}
		if (Time.unscaledTime >= _nextValidate)
		{
			_nextValidate = Time.unscaledTime + 1.5f;
			PurgeStale();
		}
		try
		{
			TickGameUiFade();
		}
		catch
		{
		}
		try
		{
			TickEconomy();
		}
		catch (Exception ex2)
		{
			Logger.LogWarning((object)("Fortifications economy error: " + ex2.Message));
		}
		if (_clearArmed && Time.unscaledTime - _clearArmedTime > 4f)
		{
			_clearArmed = false;
		}
		if (_grid == null)
		{
			if (_panelOpen)
			{
				ClosePanel();
			}
			_mapOn = false;
		}
		if (_panelOpen || _mapOn)
		{
			try
			{
				HandleMouse();
				if (_panelOpen)
				{
					UpdateEstimate();
					UpdateGameUi();
				}
				UpdateOverlay();
				if (_panelOpen && Time.unscaledTime >= _nextStats)
				{
					RecomputeStats();
				}
				return;
			}
			catch (Exception ex3)
			{
				Logger.LogWarning((object)("Fortifications update error: " + ex3.Message));
				return;
			}
		}
		_mouseOverPanel = false;
		_hoverValid = false;
		_hoverTile = null;
		if (_stroking)
		{
			EndStroke();
		}
		HideOverlay();
	}

	private void HandleHotkey()
	{
		Keyboard current = Keyboard.current;
		if (current == null)
		{
			return;
		}
		if (_waitingKey || _waitingMapKey)
		{
			if (!((ButtonControl)current.escapeKey).wasPressedThisFrame)
			{
				var enumerator = current.allKeys.GetEnumerator();
				try
				{
					while (enumerator.MoveNext())
					{
						KeyControl current2 = enumerator.Current;
						if (!((ButtonControl)current2).wasPressedThisFrame)
						{
							continue;
						}
						if ((int)current2.keyCode != 0)
						{
							if (_waitingMapKey)
							{
								_cfgMapKey.Value = current2.keyCode;
							}
							else
							{
								_cfgHotkey.Value = current2.keyCode;
							}
							_waitingKey = false;
							_waitingMapKey = false;
							Say(TF("keyChanged", current2.keyCode), MsgOk);
						}
						break;
					}
					return;
				}
				finally
				{
					((IDisposable)enumerator/*cast due to constrained. prefix*/).Dispose();
				}
			}
			_waitingKey = false;
			_waitingMapKey = false;
		}
		else
		{
			if ((int)_cfgHotkey.Value != 0 && ((ButtonControl)current[_cfgHotkey.Value]).wasPressedThisFrame)
			{
				_hotkeyFrame = Time.frameCount;
				TogglePanel();
			}
			if ((int)_cfgMapKey.Value != 0 && _cfgMapKey.Value != _cfgHotkey.Value && ((ButtonControl)current[_cfgMapKey.Value]).wasPressedThisFrame)
			{
				ToggleMap();
			}
		}
	}

	private void ToggleMap()
	{
		if (_mapOn)
		{
			_mapOn = false;
			if (!_panelOpen)
			{
				HideOverlay();
			}
		}
		else if (_grid != null)
		{
			_mapOn = true;
			_overlayDirty = true;
		}
	}

	private void TogglePanel()
	{
		if (_panelOpen)
		{
			ClosePanel();
		}
		else if (_grid != null)
		{
			_panelOpen = true;
			_overlayDirty = true;
			RecomputeStats();
			TryOpenGameUi();
		}
	}

	private void ClosePanel()
	{
		_panelOpen = false;
		_mouseOverPanel = false;
		_waitingKey = false;
		_waitingMapKey = false;
		if (_stroking)
		{
			EndStroke();
		}
		CloseGameUi(animate: true);
		if (!_mapOn)
		{
			HideOverlay();
		}
	}

	private static Camera GetCam()
	{
		Camera main = Camera.main;
		if ((Object)(object)main != (Object)null)
		{
			return main;
		}
		Camera[] allCameras = Camera.allCameras;
		for (int i = 0; i < allCameras.Length; i++)
		{
			if ((Object)(object)allCameras[i] != (Object)null && allCameras[i].orthographic && ((Behaviour)allCameras[i]).enabled)
			{
				return allCameras[i];
			}
		}
		return null;
	}

	private void HandleMouse()
	{
		_hoverTile = null;
		_hoverValid = false;
		Mouse current = Mouse.current;
		Camera cam = GetCam();
		if (current == null || (Object)(object)cam == (Object)null || _grid == null)
		{
			_mouseOverPanel = false;
			if (_stroking)
			{
				EndStroke();
			}
			return;
		}
		Vector2 val = ((InputControl<Vector2>)(object)((Pointer)current).position).ReadValue();
		float uiScale = _uiScale;
		_mouseGui = new Vector2(val.x / uiScale, ((float)Screen.height - val.y) / uiScale);
		if (!_panelOpen)
		{
			_mouseOverPanel = false;
		}
		else if (_gameUiOpen)
		{
			_mouseOverPanel = GameUiContains(val);
		}
		else
		{
			_mouseOverPanel = _panelPlaced && _panelRect.Contains(_mouseGui);
		}
		if (!_mouseOverPanel && !IsMouseOverGameUi())
		{
			Vector3 val2 = ScreenToWorld(cam, new Vector3(val.x, val.y, Mathf.Abs(((Component)cam).transform.position.z)));
			int num = 0;
			int num2 = 0;
			_grid.GetXY(val2, out num, out num2);
			if (!_grid.IsOutsideGrid(num, num2))
			{
				_hoverX = num;
				_hoverY = num2;
				_hoverTile = _grid.GetValue(num, num2, false);
				_hoverValid = _hoverTile != null;
				Vector3 val3 = WorldToScreen(cam, _grid.GetWorldPosition(num, num2, true));
				Vector3 val4 = WorldToScreen(cam, _grid.GetWorldPosition(num + 1, num2, true));
				_hoverPpt = Mathf.Abs(val4.x - val3.x) / uiScale;
				_hoverCenter = new Vector2(val3.x / uiScale, ((float)Screen.height - val3.y) / uiScale);
			}
		}
		if (_panelOpen && (_tool == ToolMode.Brush || _tool == ToolMode.Eraser))
		{
			int num3 = ((_tool != ToolMode.Eraser) ? _level : 0);
			if (_hoverValid)
			{
				ProbeBrush(_hoverX, _hoverY, _brushRadius, num3, out _hoverBrushTiles, out _hoverBrushCost);
			}
			else
			{
				_hoverBrushTiles = 0;
				_hoverBrushCost = 0;
			}
			if (_hoverValid && current.leftButton.wasPressedThisFrame)
			{
				Nation selected = GetSelected();
				if (selected == null)
				{
					Say(T("needSelBrush"), MsgWarn);
				}
				else
				{
					_stroke = new Dictionary<int, FortData>();
					_strokeStats = new BatchStats();
					_strokeLevel = num3;
					_strokeOwnerId = ((NationBase)selected).id;
					_stroking = true;
				}
			}
			if (_stroking && _hoverValid && current.leftButton.isPressed)
			{
				BrushAt(_hoverX, _hoverY, _brushRadius, _strokeLevel, _stroke, _strokeStats);
			}
		}
		if (_stroking && !current.leftButton.isPressed)
		{
			EndStroke();
		}
	}

	private string MoneySuffix(BatchStats stats)
	{
		string text = "";
		if (stats.Spent > 0)
		{
			text = text + "  ·  " + TF("spentSuffix", TF("goldFmt", FormatGold(stats.Spent)));
		}
		if (stats.Refunded > 0)
		{
			text = text + "  ·  " + TF("refundSuffix", TF("goldFmt", FormatGold(stats.Refunded)));
		}
		if (stats.Unaffordable > 0)
		{
			text = text + "  ·  " + TF("moneyShort", stats.Unaffordable);
		}
		return text;
	}

	private void EndStroke()
	{
		_stroking = false;
		BatchStats strokeStats = _strokeStats;
		if (_stroke != null && strokeStats != null)
		{
			if (strokeStats.Changed > 0)
			{
				SetUndo(_stroke, strokeStats, NationById(_strokeOwnerId));
				string text = ((_strokeLevel > 0) ? TF("brushDone", _strokeLevel, strokeStats.Changed) : TF("eraserDone", strokeStats.Changed));
				Say(text + MoneySuffix(strokeStats), (strokeStats.Unaffordable > 0) ? MsgWarn : MsgOk);
			}
			else if (strokeStats.Unaffordable > 0)
			{
				Say(T("noMoney"), MsgBad);
			}
		}
		_stroke = null;
		_strokeStats = null;
	}

	private void UpdateEstimate()
	{
		if (_tool != ToolMode.Border && _tool != ToolMode.Country)
		{
			_estValid = false;
			return;
		}
		Nation selected = GetSelected();
		if (selected == null || _grid == null)
		{
			_estValid = false;
		}
		else if (!(Time.unscaledTime < _estNext))
		{
			_estNext = Time.unscaledTime + 0.4f;
			List<LandTile> tiles = ((_tool == ToolMode.Border) ? CollectBorderTiles(selected, _borderDepth, _borderOnlyEnemies, fillRest: false) : CollectCountryTiles(selected));
			Estimate(tiles, _level, out _estCount, out _estCost);
			_estValid = true;
		}
	}

	private bool EnsureOverlay()
	{
		if (_grid == null)
		{
			return false;
		}
		if ((Object)(object)_overlayTex != (Object)null && _overlayW == _gridW && _overlayH == _gridH && (_useGuiOverlay || (Object)(object)_overlayGo != (Object)null))
		{
			return true;
		}
		DestroyOverlay();
		_overlayW = _gridW;
		_overlayH = _gridH;
		_ss = Mathf.Clamp((int)Mathf.Sqrt(3200000f / (float)Mathf.Max(1, _overlayW * _overlayH)), 1, 6);
		_texW = _overlayW * _ss;
		_texH = _overlayH * _ss;
		_overlayTex = new Texture2D(_texW, _texH, (TextureFormat)4, _ss > 1);
		((Texture)_overlayTex).filterMode = (FilterMode)((_ss > 1) ? 2 : 0);
		((Texture)_overlayTex).wrapMode = (TextureWrapMode)1;
		_job = new OverlayJob(_overlayW, _overlayH, _ss);
		_building = false;
		_overlayDirty = true;
		Shader val = Shader.Find("Sprites/Default");
		if ((Object)(object)val == (Object)null)
		{
			val = Shader.Find("UI/Default");
		}
		if ((Object)(object)val == (Object)null)
		{
			val = Shader.Find("Unlit/Transparent");
		}
		if ((Object)(object)val == (Object)null)
		{
			_useGuiOverlay = true;
			Logger.LogWarning((object)"Fortifications: no suitable shader found, using the slower on-screen layer.");
			return true;
		}
		_useGuiOverlay = false;
		Vector3 worldPosition = _grid.GetWorldPosition(0, 0, false);
		Vector3 worldPosition2 = _grid.GetWorldPosition(_overlayW, _overlayH, false);
		Camera cam = GetCam();
		float num = (((Object)(object)cam != (Object)null && ((Component)cam).transform.position.z > worldPosition.z) ? 0.01f : (-0.01f));
		float num2 = worldPosition.z + num;
		_overlayMesh = new Mesh();
		_overlayMesh.vertices = new Vector3[4]
		{
			new Vector3(worldPosition.x, worldPosition.y, num2),
			new Vector3(worldPosition2.x, worldPosition.y, num2),
			new Vector3(worldPosition2.x, worldPosition2.y, num2),
			new Vector3(worldPosition.x, worldPosition2.y, num2)
		};
		_overlayMesh.uv = new Vector2[4]
		{
			new Vector2(0f, 0f),
			new Vector2(1f, 0f),
			new Vector2(1f, 1f),
			new Vector2(0f, 1f)
		};
		_overlayMesh.triangles = new int[12]
		{
			0, 3, 2, 0, 2, 1, 0, 1, 2, 0,
			2, 3
		};
		_overlayMesh.RecalculateBounds();
		_overlayMat = new Material(val);
		_overlayMat.mainTexture = (Texture)(object)_overlayTex;
		_overlayGo = new GameObject("Fortifications_Overlay");
		_overlayGo.AddComponent<MeshFilter>().sharedMesh = _overlayMesh;
		MeshRenderer val2 = _overlayGo.AddComponent<MeshRenderer>();
		((Renderer)val2).sharedMaterial = _overlayMat;
		ConfigureOverlaySorting(val2);
		_overlayGo.SetActive(false);
		_hasVectors = ((Object)val).name == "Sprites/Default" || ((Object)val).name == "UI/Default";
		if (_hasVectors)
		{
			_vecRoot = new GameObject("Fortifications_Vectors");
			_vecRoot.transform.position = new Vector3(worldPosition.x, worldPosition.y, num2);
			_vecRoot.transform.localScale = new Vector3((worldPosition2.x - worldPosition.x) / (float)_overlayW, (worldPosition2.y - worldPosition.y) / (float)_overlayH, 1f);
			_glowMesh = new Mesh();
			_wallMesh = new Mesh();
			_glowMat = new Material(val);
			_glowMat.mainTexture = (Texture)(object)Texture2D.whiteTexture;
			_wallMat = new Material(val);
			_wallMat.mainTexture = (Texture)(object)Texture2D.whiteTexture;
			AddVectorLayer(_vecRoot, "Fortifications_Glow", _glowMesh, _glowMat, 1, val2);
			AddVectorLayer(_vecRoot, "Fortifications_Walls", _wallMesh, _wallMat, 2, val2);
			_vecRoot.SetActive(false);
		}
		else
		{
			Logger.LogWarning((object)"Fortifications: the sharp wall layer needs the Sprites/Default shader, using the soft layer only.");
		}
		return true;
	}

	private void AddVectorLayer(GameObject root, string name, Mesh mesh, Material material, int orderOffset, MeshRenderer like)
	{
		GameObject val = new GameObject(name);
		val.transform.SetParent(root.transform, false);
		val.layer = ((Component)like).gameObject.layer;
		val.AddComponent<MeshFilter>().sharedMesh = mesh;
		MeshRenderer val2 = val.AddComponent<MeshRenderer>();
		((Renderer)val2).sharedMaterial = material;
		((Renderer)val2).sortingLayerID = ((Renderer)like).sortingLayerID;
		((Renderer)val2).sortingOrder = ((Renderer)like).sortingOrder + orderOffset;
	}

	private static void UploadGeo(Mesh mesh, GeoBuf g)
	{
		mesh.Clear();
		if (g.VCount != 0 && g.TCount != 0)
		{
			mesh.indexFormat = (IndexFormat)1;
			Vector3[] array = new Vector3[g.VCount];
			Color32[] array2 = new Color32[g.VCount];
			for (int i = 0; i < g.VCount; i++)
			{
				array[i] = new Vector3(g.X[i], g.Y[i], 0f);
				array2[i] = new Color32(g.R[i], g.G[i], g.B[i], g.A[i]);
			}
			int[] array3 = new int[g.TCount];
			Array.Copy(g.T, array3, g.TCount);
			mesh.vertices = array;
			mesh.colors32 = array2;
			mesh.SetTriangles(array3, 0);
			mesh.RecalculateBounds();
		}
	}

	private void ConfigureOverlaySorting(MeshRenderer renderer)
	{
		((Renderer)renderer).sortingOrder = 1;
		try
		{
			Map instance = MySingleton<Map>.Instance;
			MeshRenderer val = (((Object)(object)instance != (Object)null) ? ((Component)instance).GetComponent<MeshRenderer>() : null);
			if ((Object)(object)val != (Object)null)
			{
				((Renderer)renderer).sortingLayerID = ((Renderer)val).sortingLayerID;
				((Renderer)renderer).sortingOrder = ((Renderer)val).sortingOrder + 1;
				_overlayGo.layer = ((Component)val).gameObject.layer;
			}
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("Fortifications: could not copy the map sorting settings: " + ex.Message));
		}
	}

	private void DestroyOverlay()
	{
		if ((Object)(object)_overlayGo != (Object)null)
		{
			Object.Destroy((Object)(object)_overlayGo);
		}
		if ((Object)(object)_overlayMesh != (Object)null)
		{
			Object.Destroy((Object)(object)_overlayMesh);
		}
		if ((Object)(object)_overlayMat != (Object)null)
		{
			Object.Destroy((Object)(object)_overlayMat);
		}
		if ((Object)(object)_overlayTex != (Object)null)
		{
			Object.Destroy((Object)(object)_overlayTex);
		}
		if ((Object)(object)_vecRoot != (Object)null)
		{
			Object.Destroy((Object)(object)_vecRoot);
		}
		if ((Object)(object)_glowMesh != (Object)null)
		{
			Object.Destroy((Object)(object)_glowMesh);
		}
		if ((Object)(object)_wallMesh != (Object)null)
		{
			Object.Destroy((Object)(object)_wallMesh);
		}
		if ((Object)(object)_glowMat != (Object)null)
		{
			Object.Destroy((Object)(object)_glowMat);
		}
		if ((Object)(object)_wallMat != (Object)null)
		{
			Object.Destroy((Object)(object)_wallMat);
		}
		_vecRoot = null;
		_glowMesh = null;
		_wallMesh = null;
		_glowMat = null;
		_wallMat = null;
		_hasVectors = false;
		_overlayGo = null;
		_overlayMesh = null;
		_overlayMat = null;
		_overlayTex = null;
		_job = null;
		_building = false;
		_overlayW = 0;
		_overlayH = 0;
		_useGuiOverlay = false;
	}

	private void HideOverlay()
	{
		if ((Object)(object)_overlayGo != (Object)null && _overlayGo.activeSelf)
		{
			_overlayGo.SetActive(false);
		}
		if ((Object)(object)_vecRoot != (Object)null && _vecRoot.activeSelf)
		{
			_vecRoot.SetActive(false);
		}
	}

	private void UpdateOverlay()
	{
		if (!EnsureOverlay())
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (_building && _job != null && _job.Done)
		{
			_building = false;
			_nextBuildAllowed = unscaledTime + 0.1f;
			if (_job.Failed)
			{
				if (!_jobErrorLogged)
				{
					_jobErrorLogged = true;
					Logger.LogWarning((object)("Fortifications: drawing the zones failed: " + _job.Error));
				}
			}
			else if ((Object)(object)_overlayTex != (Object)null)
			{
				_overlayTex.SetPixels32(_job.Px);
				_overlayTex.Apply(_ss > 1);
				if (_hasVectors && (Object)(object)_glowMesh != (Object)null && (Object)(object)_wallMesh != (Object)null)
				{
					UploadGeo(_glowMesh, _job.Glow);
					UploadGeo(_wallMesh, _job.Wall);
				}
			}
			_nextFlashStep = unscaledTime + 0.1f;
		}
		if (_overlayDirty && !_building && unscaledTime >= _nextBuildAllowed)
		{
			_overlayDirty = false;
			StartBuild(unscaledTime);
		}
		else if (!_building && _flash.Count > 0 && unscaledTime >= _nextFlashStep)
		{
			FlashStep(unscaledTime);
			_nextFlashStep = unscaledTime + 0.1f;
		}
		float num = Mathf.Clamp(_cfgOpacity.Value, 0.2f, 1f);
		if (_cfgPulse.Value)
		{
			num *= 0.9f + 0.1f * Mathf.Sin(unscaledTime * 2.4f);
		}
		_overlayAlpha = num;
		float num2 = Mathf.Clamp(_cfgBright.Value, 0.5f, 2.5f);
		Color color = new Color(num2, num2, num2, num);
		if ((Object)(object)_overlayMat != (Object)null)
		{
			_overlayMat.color = color;
		}
		if ((Object)(object)_glowMat != (Object)null)
		{
			_glowMat.color = color;
		}
		if ((Object)(object)_wallMat != (Object)null)
		{
			_wallMat.color = color;
		}
		if ((Object)(object)_overlayGo != (Object)null && !_overlayGo.activeSelf)
		{
			_overlayGo.SetActive(true);
		}
		if ((Object)(object)_vecRoot != (Object)null && !_vecRoot.activeSelf)
		{
			_vecRoot.SetActive(true);
		}
	}

	private void StartBuild(float now)
	{
		if (_job == null)
		{
			return;
		}
		Array.Clear(_job.Lv, 0, _job.Lv.Length);
		_job.Wear = _wearOn;
		bool flag = now >= _validateAfter;
		List<int> list = null;
		foreach (KeyValuePair<int, FortData> fort in _forts)
		{
			int key = fort.Key;
			FortData value = fort.Value;
			if (key < 0 || key >= _job.Lv.Length)
			{
				continue;
			}
			LandTile val = TileOfKey(key);
			Nation val2 = ((val != null) ? val.owner : null);
			if (val2 == null || !ClaimFort(value, val2))
			{
				if (flag)
				{
					if (list == null)
					{
						list = new List<int>();
					}
					list.Add(key);
				}
			}
			else
			{
				_job.Lv[key] = (byte)Mathf.Clamp(value.Level, 1, 10);
				_job.Integ[key] = Mathf.Clamp01(value.Integrity);
			}
		}
		if (list != null)
		{
			for (int i = 0; i < list.Count; i++)
			{
				_forts.Remove(list[i]);
			}
			_dirty = true;
		}
		_job.Done = false;
		_job.Failed = false;
		_building = true;
		OverlayJob job = _job;
		ThreadPool.QueueUserWorkItem(delegate
		{
			job.Run();
		});
	}

	private void FlashStep(float now)
	{
		if ((Object)(object)_overlayTex == (Object)null || _job == null || _job.Failed)
		{
			return;
		}
		List<int> list = new List<int>(_flash.Keys);
		for (int i = 0; i < list.Count; i++)
		{
			int num = list[i];
			if (!_flash.TryGetValue(num, out var value))
			{
				continue;
			}
			if (!_forts.TryGetValue(num, out var _) || num < 0 || num >= _job.Lv.Length || _job.Lv[num] == 0)
			{
				_flash.Remove(num);
				continue;
			}
			float num2 = 1f - (now - value) / 0.7f;
			if (num2 <= 0f)
			{
				_job.ShadeTile(num % _overlayW, num / _overlayW, 0f);
				_flash.Remove(num);
			}
			else
			{
				_job.ShadeTile(num % _overlayW, num / _overlayW, num2);
			}
		}
		_overlayTex.SetPixels32(_job.Px);
		_overlayTex.Apply(false);
	}

	private void RecomputeStats()
	{
		_nextStats = Time.unscaledTime + 0.5f;
		for (int i = 0; i < _statLevels.Length; i++)
		{
			_statLevels[i] = 0;
		}
		_statByNation.Clear();
		_statTotal = 0;
		_statMaintTotal = 0.0;
		foreach (KeyValuePair<int, FortData> fort in _forts)
		{
			FortData value = fort.Value;
			int num = Mathf.Clamp(value.Level, 1, 10);
			_statTotal++;
			_statLevels[num]++;
			if (!_statByNation.TryGetValue(value.OwnerId, out var value2))
			{
				value2 = new NStat
				{
					Id = value.OwnerId
				};
				_statByNation[value.OwnerId] = value2;
			}
			value2.Count++;
			value2.Sum += num;
			if (num > value2.Max)
			{
				value2.Max = num;
			}
			double num2 = MaintPerTile(num);
			value2.Maint += num2;
			_statMaintTotal += num2;
		}
		_statSorted.Clear();
		_statSorted.AddRange(_statByNation.Values);
		_statSorted.Sort((NStat a, NStat b) => b.Count.CompareTo(a.Count));
		for (int num3 = 0; num3 < _statSorted.Count && num3 < 8; num3++)
		{
			try
			{
				Nation n = Events.GetN(_statSorted[num3].Id);
				if (n != null)
				{
					_statSorted[num3].Name = ((NationBase)n).name ?? "";
					_statSorted[num3].Col = n.DisplayColor;
				}
			}
			catch
			{
			}
		}
	}

	private static Texture2D MakeBox(int size, int radius, Color fillTop, Color fillBottom, Color edge, float edgeWidth)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		float num = (float)size * 0.5f;
		float num2 = num - (float)radius;
		for (int i = 0; i < size; i++)
		{
			Color val2 = Color.Lerp(fillBottom, fillTop, ((float)i + 0.5f) / (float)size);
			for (int j = 0; j < size; j++)
			{
				float num3 = Mathf.Abs((float)j + 0.5f - num) - num2;
				float num4 = Mathf.Abs((float)i + 0.5f - num) - num2;
				float num5 = Mathf.Max(num3, 0f);
				float num6 = Mathf.Max(num4, 0f);
				float num7 = Mathf.Sqrt(num5 * num5 + num6 * num6) + Mathf.Min(Mathf.Max(num3, num4), 0f) - (float)radius;
				float num8 = Mathf.Clamp01(0.5f - num7);
				Color val3 = val2;
				if (edgeWidth > 0f)
				{
					float num9 = Mathf.Clamp01(num7 + edgeWidth + 0.5f);
					val3 = Color.Lerp(val2, edge, num9);
				}
				val3.a *= num8;
				array[i * size + j] = val3;
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static Texture2D MakeBox(int size, int radius, Color fill, Color edge, float edgeWidth)
	{
		return MakeBox(size, radius, fill, fill, edge, edgeWidth);
	}

	private static Texture2D MakeTab(int size, Color fill, Color line)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				array[i * size + j] = ((i < 3) ? line : fill);
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static Texture2D MakeRing(int size, float thickness)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		float num = (float)size * 0.5f;
		float num2 = num - thickness * 0.5f - 1f;
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				float num3 = (float)j + 0.5f - num;
				float num4 = (float)i + 0.5f - num;
				float num5 = Mathf.Abs(Mathf.Sqrt(num3 * num3 + num4 * num4) - num2) - thickness * 0.5f;
				array[i * size + j] = new Color(1f, 1f, 1f, Mathf.Clamp01(0.5f - num5));
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static Texture2D MakeDisc(int size)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		float num = (float)size * 0.5f;
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				float num2 = (float)j + 0.5f - num;
				float num3 = (float)i + 0.5f - num;
				float num4 = Mathf.Sqrt(num2 * num2 + num3 * num3) - (num - 1f);
				array[i * size + j] = new Color(1f, 1f, 1f, Mathf.Clamp01(0.5f - num4));
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static Texture2D MakeFrame(int size, int thickness)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				bool flag = j < thickness || i < thickness || j >= size - thickness || i >= size - thickness;
				array[i * size + j] = new Color(1f, 1f, 1f, flag ? 1f : 0f);
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static Texture2D MakeSoft(int size, float power)
	{
		Texture2D val = new Texture2D(size, size, (TextureFormat)4, false);
		((Texture)val).filterMode = (FilterMode)1;
		((Texture)val).wrapMode = (TextureWrapMode)1;
		Color[] array = new Color[size * size];
		float num = (float)(size - 1) * 0.5f;
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				float num2 = ((float)j - num) / num;
				float num3 = ((float)i - num) / num;
				float num4 = Mathf.Sqrt(num2 * num2 + num3 * num3);
				array[i * size + j] = new Color(1f, 1f, 1f, Mathf.Pow(Mathf.Clamp01(1f - num4), power));
			}
		}
		val.SetPixels(array);
		val.Apply(false);
		return val;
	}

	private static void BackgroundAll(GUIStyle s, Texture2D normal, Texture2D hover, Texture2D active)
	{
		s.normal.background = normal;
		s.hover.background = hover;
		s.active.background = active;
		s.focused.background = normal;
		s.onNormal.background = normal;
		s.onHover.background = hover;
		s.onActive.background = active;
		s.onFocused.background = normal;
	}

	private static void TextColorAll(GUIStyle s, Color c)
	{
		s.normal.textColor = c;
		s.hover.textColor = c;
		s.active.textColor = c;
		s.focused.textColor = c;
		s.onNormal.textColor = c;
		s.onHover.textColor = c;
		s.onActive.textColor = c;
		s.onFocused.textColor = c;
	}

	private GUIStyle MakeButtonStyle(Texture2D normal, Texture2D hover, Texture2D active, Color text, int fontSize)
	{
		GUIStyle val = new GUIStyle(GUI.skin.button);
		BackgroundAll(val, normal, hover, active);
		TextColorAll(val, text);
		val.fontSize = fontSize;
		val.fontStyle = (FontStyle)1;
		val.alignment = (TextAnchor)4;
		val.border = new RectOffset(10, 10, 10, 10);
		val.padding = new RectOffset(6, 6, 5, 5);
		val.margin = new RectOffset(2, 2, 2, 2);
		val.overflow = new RectOffset(0, 0, 0, 0);
		val.clipping = (TextClipping)1;
		return val;
	}

	private static Color WithAlpha(Color c, float a)
	{
		return new Color(c.r, c.g, c.b, a);
	}

	private void InitStyles()
	{
		if (!_stylesReady || !((Object)(object)_tWindow != (Object)null) || !((Object)(object)_tRing != (Object)null))
		{
			Color val = Color.Lerp(CardBase, Color.white, 0.07f);
			Color fillTop = Color.Lerp(val, Color.white, 0.07f);
			Color val2 = Color.Lerp(val, Color.white, 0.12f);
			Color val3 = Color.Lerp(val, Gold, 0.35f);
			_tWindow = MakeBox(32, 10, new Color(0.07f, 0.09f, 0.16f, 0.975f), new Color(0.04f, 0.055f, 0.105f, 0.975f), WithAlpha(Gold, 0.55f), 2f);
			_tCard = MakeBox(32, 8, new Color(CardBase.r, CardBase.g, CardBase.b, 0.62f), new Color(CardBase.r * 0.8f, CardBase.g * 0.8f, CardBase.b * 0.8f, 0.62f), WithAlpha(Gold, 0.2f), 1f);
			_tBtn = MakeBox(32, 8, fillTop, val, WithAlpha(Gold, 0.35f), 1f);
			_tBtnHover = MakeBox(32, 8, Color.Lerp(val2, Color.white, 0.05f), val2, WithAlpha(Gold, 0.95f), 1f);
			_tBtnActive = MakeBox(32, 8, val3, Color.Lerp(val3, Color.black, 0.2f), Gold, 1f);
			_tTabHover = MakeBox(16, 3, new Color(1f, 1f, 1f, 0.07f), new Color(1f, 1f, 1f, 0.07f), new Color(1f, 1f, 1f, 0.07f), 0f);
			_tTabNormal = MakeBox(16, 3, new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), 0f);
			_tTabSel = MakeTab(16, new Color(1f, 1f, 1f, 0.09f), Gold);
			_tGold = MakeBox(32, 8, GoldLight, Gold, GoldLight, 1f);
			_tGoldHover = MakeBox(32, 8, Color.Lerp(GoldLight, Color.white, 0.2f), GoldHover, GoldLight, 1f);
			_tGoldActive = MakeBox(32, 8, Gold, GoldDark, GoldLight, 1f);
			_tDanger = MakeBox(32, 8, new Color(0.3f, 0.1f, 0.11f, 1f), new Color(0.22f, 0.07f, 0.08f, 1f), WithAlpha(DangerRed, 0.6f), 1f);
			_tDangerHover = MakeBox(32, 8, new Color(0.46f, 0.14f, 0.15f, 1f), new Color(0.36f, 0.1f, 0.11f, 1f), DangerRed, 1f);
			_tTip = MakeBox(32, 8, new Color(0.04f, 0.06f, 0.11f, 0.97f), new Color(0.03f, 0.04f, 0.08f, 0.97f), WithAlpha(Gold, 0.85f), 1.5f);
			_tLegend = MakeBox(32, 8, new Color(0.05f, 0.07f, 0.13f, 0.9f), new Color(0.04f, 0.055f, 0.105f, 0.9f), WithAlpha(Gold, 0.55f), 1.5f);
			_tSolid = MakeBox(16, 6, Color.white, Color.white, 0f);
			_tThin = MakeBox(8, 3, Color.white, Color.white, 0f);
			_tRing = MakeRing(128, 5f);
			_tDisc = MakeDisc(64);
			_tFrame = MakeFrame(32, 3);
			_tGlow = MakeSoft(128, 2f);
			_tDot = MakeSoft(32, 1.6f);
			_stWindow = new GUIStyle(GUI.skin.window);
			BackgroundAll(_stWindow, _tWindow, _tWindow, _tWindow);
			TextColorAll(_stWindow, TextMain);
			_stWindow.border = new RectOffset(10, 10, 10, 10);
			_stWindow.padding = new RectOffset(16, 16, 12, 14);
			_stWindow.margin = new RectOffset(0, 0, 0, 0);
			_stWindow.overflow = new RectOffset(0, 0, 0, 0);
			_stCard = new GUIStyle();
			_stCard.normal.background = _tCard;
			_stCard.border = new RectOffset(10, 10, 10, 10);
			_stCard.padding = new RectOffset(12, 12, 10, 10);
			_stCard.margin = new RectOffset(0, 0, 4, 4);
			_stTitle = new GUIStyle(GUI.skin.label);
			_stTitle.fontSize = 21;
			_stTitle.fontStyle = (FontStyle)1;
			_stTitle.alignment = (TextAnchor)3;
			_stTitle.richText = true;
			TextColorAll(_stTitle, GoldLight);
			_stSub = new GUIStyle(GUI.skin.label);
			_stSub.fontSize = 12;
			_stSub.wordWrap = true;
			_stSub.richText = true;
			TextColorAll(_stSub, TextMuted);
			_stText = new GUIStyle(GUI.skin.label);
			_stText.fontSize = 13;
			_stText.wordWrap = true;
			_stText.richText = true;
			TextColorAll(_stText, TextMain);
			_stRowText = new GUIStyle(_stText);
			_stRowText.alignment = (TextAnchor)3;
			_stRowText.wordWrap = false;
			_stRowTextRight = new GUIStyle(_stRowText);
			_stRowTextRight.alignment = (TextAnchor)5;
			_stGoldText = new GUIStyle(_stRowText);
			_stGoldText.fontSize = 14;
			TextColorAll(_stGoldText, GoldLight);
			_stSection = new GUIStyle(GUI.skin.label);
			_stSection.fontSize = 12;
			_stSection.fontStyle = (FontStyle)1;
			TextColorAll(_stSection, Gold);
			_stBtn = MakeButtonStyle(_tBtn, _tBtnHover, _tBtnActive, TextMain, 13);
			_stBtnGold = MakeButtonStyle(_tGold, _tGoldHover, _tGoldActive, TextOnGold, 13);
			_stBtnDanger = MakeButtonStyle(_tDanger, _tDangerHover, _tDangerHover, new Color(1f, 0.82f, 0.82f), 13);
			_stTab = MakeButtonStyle(_tTabNormal, _tTabHover, _tTabSel, TextMuted, 12);
			_stTab.border = new RectOffset(3, 3, 3, 3);
			_stTabSel = MakeButtonStyle(_tTabSel, _tTabSel, _tTabSel, Gold, 12);
			_stTabSel.border = new RectOffset(3, 3, 3, 3);
			_stSolid = new GUIStyle();
			_stSolid.normal.background = _tSolid;
			_stSolid.border = new RectOffset(6, 6, 6, 6);
			_stThin = new GUIStyle();
			_stThin.normal.background = _tThin;
			_stThin.border = new RectOffset(3, 3, 3, 3);
			_stChipText = new GUIStyle(GUI.skin.label);
			_stChipText.fontSize = 14;
			_stChipText.fontStyle = (FontStyle)1;
			_stChipText.alignment = (TextAnchor)4;
			TextColorAll(_stChipText, new Color(0.05f, 0.07f, 0.1f));
			_stChipSmall = new GUIStyle(_stChipText);
			_stChipSmall.fontSize = 11;
			_stBadgeText = new GUIStyle(_stChipText);
			_stBadgeText.fontSize = 26;
			_stLevelName = new GUIStyle(GUI.skin.label);
			_stLevelName.fontSize = 15;
			_stLevelName.fontStyle = (FontStyle)1;
			_stLevelName.richText = true;
			TextColorAll(_stLevelName, Color.white);
			_stTip = new GUIStyle(GUI.skin.label);
			BackgroundAll(_stTip, _tTip, _tTip, _tTip);
			TextColorAll(_stTip, TextMain);
			_stTip.fontSize = 13;
			_stTip.richText = true;
			_stTip.wordWrap = false;
			_stTip.alignment = (TextAnchor)0;
			_stTip.border = new RectOffset(10, 10, 10, 10);
			_stTip.padding = new RectOffset(12, 12, 8, 8);
			_stLevelNum = new GUIStyle(GUI.skin.label);
			_stLevelNum.fontStyle = (FontStyle)1;
			_stLevelNum.alignment = (TextAnchor)4;
			_stLevelNum.clipping = (TextClipping)0;
			_stLevelNum.wordWrap = false;
			_stLegend = new GUIStyle();
			_stLegend.normal.background = _tLegend;
			_stLegend.border = new RectOffset(10, 10, 10, 10);
			_stylesReady = true;
		}
	}

	private static Color LevelColor(int level)
	{
		return (Color32)(LevelRamp[Mathf.Clamp(level, 0, 10)]);
	}

	private static string LevelHex(int level)
	{
		Color32 val = LevelRamp[Mathf.Clamp(level, 0, 10)];
		return "#" + val.r.ToString("X2") + val.g.ToString("X2") + val.b.ToString("X2");
	}

	private string MoneyText(int cost)
	{
		if (!_cfgCharge.Value)
		{
			return T("free");
		}
		return TF("goldFmt", FormatGold(cost));
	}

	private void OnGUI()
	{
		if (!_panelOpen && !_mapOn)
		{
			return;
		}
		Matrix4x4 matrix = GUI.matrix;
		Color color = GUI.color;
		try
		{
			InitStyles();
			float uiScale = _uiScale;
			GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));
			if (_useGuiOverlay)
			{
				DrawGuiOverlay();
			}
			DrawHoverMarks();
			if (_cfgLevelNumbers.Value)
			{
				DrawLevelNumbers();
			}
			DrawTooltip();
			if (_cfgLegend.Value)
			{
				DrawLegend();
			}
			if (_panelOpen && !_gameUiOpen)
			{
				if (!_panelPlaced)
				{
					_panelRect = new Rect((float)Screen.width / uiScale - 420f - 18f, 70f, 420f, 10f);
					_panelPlaced = true;
				}
				_panelRect.height = 0f;
				_panelRect = GUILayout.Window(582114, _panelRect, (GUI.WindowFunction)DrawPanel, GUIContent.none, _stWindow, new GUILayoutOption[1] { GUILayout.Width(420f) });
				float num = (float)Screen.width / uiScale;
				float num2 = (float)Screen.height / uiScale;
				_panelRect.x = Mathf.Clamp(_panelRect.x, 0f, Mathf.Max(0f, num - 420f));
				_panelRect.y = Mathf.Clamp(_panelRect.y, 0f, Mathf.Max(0f, num2 - 80f));
			}
		}
		catch (Exception ex)
		{
			if (!_guiErrorLogged)
			{
				_guiErrorLogged = true;
				Logger.LogWarning((object)("Fortifications UI error: " + ex));
			}
		}
		finally
		{
			GUI.matrix = matrix;
			GUI.color = color;
		}
	}

	private void DrawGuiOverlay()
	{
		if (!((Object)(object)_overlayTex == (Object)null) && _grid != null)
		{
			Camera cam = GetCam();
			if (!((Object)(object)cam == (Object)null))
			{
				Vector3 val = WorldToScreen(cam, _grid.GetWorldPosition(0, 0, false));
				Vector3 val2 = WorldToScreen(cam, _grid.GetWorldPosition(_overlayW, _overlayH, false));
				float uiScale = _uiScale;
				Rect val3 = new Rect(Mathf.Min(val.x, val2.x) / uiScale, ((float)Screen.height - Mathf.Max(val.y, val2.y)) / uiScale, Mathf.Abs(val2.x - val.x) / uiScale, Mathf.Abs(val2.y - val.y) / uiScale);
				GUI.color = new Color(1f, 1f, 1f, _overlayAlpha);
				GUI.DrawTexture(val3, (Texture)(object)_overlayTex, (ScaleMode)0, true);
				GUI.color = Color.white;
			}
		}
	}

	private void DrawHoverMarks()
	{
		if (!_hoverValid || _mouseOverPanel)
		{
			return;
		}
		if (_panelOpen && (_tool == ToolMode.Brush || _tool == ToolMode.Eraser))
		{
			float num = Mathf.Max(18f, (float)(2 * _brushRadius + 1) * _hoverPpt);
			Rect val = new Rect(_hoverCenter.x - num * 0.5f, _hoverCenter.y - num * 0.5f, num, num);
			Color val2 = ((_tool == ToolMode.Eraser) ? DangerRed : LevelColor(_level));
			if (GetSelected() == null)
			{
				val2 = new Color(0.55f, 0.58f, 0.64f);
			}
			GUI.color = new Color(val2.r, val2.g, val2.b, 0.13f);
			GUI.DrawTexture(val, (Texture)(object)_tDisc);
			float num2 = 0.85f + 0.15f * Mathf.Sin(Time.unscaledTime * 5f);
			GUI.color = new Color(val2.r, val2.g, val2.b, 0.95f * num2);
			GUI.DrawTexture(val, (Texture)(object)_tRing);
			GUI.color = Color.white;
		}
		else if (_hoverPpt >= 5f)
		{
			float num3 = Mathf.Max(8f, _hoverPpt);
			Rect val3 = new Rect(_hoverCenter.x - num3 * 0.5f, _hoverCenter.y - num3 * 0.5f, num3, num3);
			GUI.color = new Color(Gold.r, Gold.g, Gold.b, 0.95f);
			GUI.DrawTexture(val3, (Texture)(object)_tFrame);
			GUI.color = Color.white;
		}
	}

	private void DrawTooltip()
	{
		if (!_cfgTooltip.Value || !_hoverValid || _hoverTile == null || _mouseOverPanel)
		{
			return;
		}
		LandTile hoverTile = _hoverTile;
		Nation owner = hoverTile.owner;
		StringBuilder stringBuilder = new StringBuilder();
		if (owner == null)
		{
			if (!hoverTile.isOwnableLand())
			{
				return;
			}
			stringBuilder.Append("<color=#9AA7B8>").Append(T("tipNoOwner")).Append("</color>");
		}
		else
		{
			stringBuilder.Append("<b>").Append(((NationBase)owner).name).Append("</b>");
			if (hoverTile.city != null && !string.IsNullOrEmpty(hoverTile.city.name))
			{
				stringBuilder.Append("  <color=#9AA7B8>· ").Append(hoverTile.city.name).Append("</color>");
			}
			FortData fortData = FortAt(hoverTile);
			if (fortData != null)
			{
				int num = Mathf.Clamp(fortData.Level, 1, 10);
				stringBuilder.Append("\n<color=").Append(LevelHex(num)).Append("><b>")
					.Append(TF("tipLevel", num, LevelName(num)))
					.Append("</b></color>");
				stringBuilder.Append("\n").Append(TF("tipChance", Mathf.RoundToInt(AbsorbChance(num) * 100f)));
				stringBuilder.Append("   ").Append(TF("tipDur", HealthBonus(num)));
				if (_wearOn)
				{
					int num2 = Mathf.RoundToInt(Mathf.Clamp01(fortData.Integrity) * 100f);
					string value;
					if (num2 >= 66)
					{
						value = "#7BD66B";
					}
					else
					{
						value = ((num2 >= 33) ? "#F5A83E" : "#EB5757");
					}
					stringBuilder.Append("\n<color=").Append(value).Append(">")
						.Append(TF("tipIntegrity", num2))
						.Append("</color>");
				}
			}
			else
			{
				stringBuilder.Append("\n<color=#9AA7B8>").Append(T("tipNone")).Append("</color>");
			}
		}
		if (_panelOpen && _tool == ToolMode.Brush && GetSelected() != null)
		{
			stringBuilder.Append("\n<color=#F0C060>").Append(TF("tipBrush", _hoverBrushTiles, MoneyText(_hoverBrushCost))).Append("</color>");
		}
		else if (_panelOpen && _tool == ToolMode.Eraser && GetSelected() != null)
		{
			stringBuilder.Append("\n<color=#EB5757>").Append(TF("tipErase", _hoverBrushTiles)).Append("</color>");
		}
		string text = stringBuilder.ToString();
		Vector2 val = _stTip.CalcSize(new GUIContent(text));
		float num3 = (float)Screen.width / _uiScale;
		float num4 = (float)Screen.height / _uiScale;
		float num5 = _mouseGui.x + 20f;
		float num6 = _mouseGui.y + 20f;
		if (num5 + val.x > num3 - 6f)
		{
			num5 = _mouseGui.x - val.x - 14f;
		}
		if (num6 + val.y > num4 - 6f)
		{
			num6 = _mouseGui.y - val.y - 14f;
		}
		GUI.Label(new Rect(num5, num6, val.x, val.y), text, _stTip);
	}

	private void DrawLevelNumbers()
	{
		if (_grid == null || _forts.Count == 0 || _gridW <= 0)
		{
			return;
		}
		Camera cam = GetCam();
		if ((Object)(object)cam == (Object)null)
		{
			return;
		}
		float uiScale = _uiScale;
		int num = _gridW / 2;
		int num2 = _gridH / 2;
		Vector3 val = WorldToScreen(cam, _grid.GetWorldPosition(num, num2, true));
		float num3 = Mathf.Abs(WorldToScreen(cam, _grid.GetWorldPosition(num + 1, num2, true)).x - val.x) / uiScale;
		if (num3 < 12f)
		{
			return;
		}
		int num4 = int.MaxValue;
		int num5 = int.MaxValue;
		int num6 = int.MinValue;
		int num7 = int.MinValue;
		float num8 = Mathf.Abs(((Component)cam).transform.position.z);
		float[] array = new float[5]
		{
			0f,
			Screen.width,
			0f,
			Screen.width,
			(float)Screen.width * 0.5f
		};
		float[] array2 = new float[5]
		{
			0f,
			0f,
			Screen.height,
			Screen.height,
			(float)Screen.height * 0.5f
		};
		for (int i = 0; i < array.Length; i++)
		{
			Vector3 val2 = ScreenToWorld(cam, new Vector3(array[i], array2[i], num8));
			int num9 = 0;
			int num10 = 0;
			_grid.GetXY(val2, out num9, out num10);
			if (num9 < num4)
			{
				num4 = num9;
			}
			if (num9 > num6)
			{
				num6 = num9;
			}
			if (num10 < num5)
			{
				num5 = num10;
			}
			if (num10 > num7)
			{
				num7 = num10;
			}
		}
		num4 = Mathf.Clamp(num4 - 1, 0, _gridW - 1);
		num6 = Mathf.Clamp(num6 + 1, 0, _gridW - 1);
		num5 = Mathf.Clamp(num5 - 1, 0, _gridH - 1);
		num7 = Mathf.Clamp(num7 + 1, 0, _gridH - 1);
		int num11 = Mathf.Max(1, Mathf.CeilToInt(36f / num3));
		_stLevelNum.fontSize = Mathf.Clamp(Mathf.RoundToInt(num3 * 0.55f), 11, 26);
		float num12 = 20f;
		float num13 = (float)Screen.width / uiScale;
		float num14 = (float)Screen.height / uiScale;
		for (int j = num5 - num5 % num11; j <= num7; j += num11)
		{
			for (int k = num4 - num4 % num11; k <= num6; k += num11)
			{
				int num15 = -1;
				float num16 = float.MaxValue;
				for (int l = j; l < j + num11 && l < _gridH; l++)
				{
					for (int m = k; m < k + num11 && m < _gridW; m++)
					{
						int num17 = l * _gridW + m;
						if (_forts.ContainsKey(num17))
						{
							float num18 = (float)m - ((float)k + (float)(num11 - 1) * 0.5f);
							float num19 = (float)l - ((float)j + (float)(num11 - 1) * 0.5f);
							float num20 = num18 * num18 + num19 * num19;
							if (num20 < num16)
							{
								num16 = num20;
								num15 = num17;
							}
						}
					}
				}
				if (num15 >= 0)
				{
					FortData fortData = _forts[num15];
					Vector3 val3 = WorldToScreen(cam, _grid.GetWorldPosition(num15 % _gridW, num15 / _gridW, true));
					float num21 = val3.x / uiScale;
					float num22 = ((float)Screen.height - val3.y) / uiScale;
					if (!(num21 < 0f - num12) && !(num22 < 0f - num12) && !(num21 > num13 + num12) && !(num22 > num14 + num12))
					{
						Rect val4 = new Rect(num21 - num12, num22 - num12, num12 * 2f, num12 * 2f);
						string text = Mathf.Clamp(fortData.Level, 1, 10).ToString();
						GUI.color = new Color(0f, 0f, 0f, 0.85f);
						_stLevelNum.normal.textColor = Color.black;
						GUI.Label(new Rect(val4.x - 1.2f, val4.y, val4.width, val4.height), text, _stLevelNum);
						GUI.Label(new Rect(val4.x + 1.2f, val4.y, val4.width, val4.height), text, _stLevelNum);
						GUI.Label(new Rect(val4.x, val4.y - 1.2f, val4.width, val4.height), text, _stLevelNum);
						GUI.Label(new Rect(val4.x, val4.y + 1.2f, val4.width, val4.height), text, _stLevelNum);
						Color val5 = LevelColor(fortData.Level);
						_stLevelNum.normal.textColor = new Color(val5.r + (1f - val5.r) * 0.6f, val5.g + (1f - val5.g) * 0.6f, val5.b + (1f - val5.b) * 0.6f, 1f);
						GUI.color = Color.white;
						GUI.Label(val4, text, _stLevelNum);
					}
				}
			}
		}
		GUI.color = Color.white;
	}

	private void DrawLegend()
	{
		float num = (float)Screen.height / _uiScale;
		float num2 = 372f;
		float num3 = 58f;
		Rect val = new Rect(16f, num - num3 - 16f, num2, num3);
		if (!_panelOpen || _gameUiOpen || !_panelPlaced || !val.Overlaps(_panelRect))
		{
			GUI.Box(val, GUIContent.none, _stLegend);
			GUI.Label(new Rect(val.x + 14f, val.y + 5f, num2 - 28f, 18f), "<b>" + T("legTitle") + "</b>", _stSection);
			float num4 = (num2 - 28f - 27f) / 10f;
			for (int i = 1; i <= 10; i++)
			{
				Rect val2 = new Rect(val.x + 14f + (float)(i - 1) * (num4 + 3f), val.y + 26f, num4, 22f);
				GUI.color = LevelColor(i);
				GUI.Box(val2, GUIContent.none, _stSolid);
				GUI.color = Color.white;
				GUI.Label(val2, i.ToString(), _stChipText);
			}
		}
	}

	private void SectionLabel(string text)
	{
		GUILayout.Space(6f);
		GUILayout.Label(text, _stSection, Array.Empty<GUILayoutOption>());
	}

	private void DrawGoldLine()
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 3f, new GUILayoutOption[2]
		{
			GUILayout.ExpandWidth(true),
			GUILayout.Height(3f)
		});
		if ((int)Event.current.type == 7)
		{
			GUI.color = new Color(Gold.r, Gold.g, Gold.b, 0.55f);
			GUI.DrawTexture(new Rect(rect.x, rect.y + 1f, rect.width, 1f), (Texture)(object)Texture2D.whiteTexture);
			float num = 4.5f;
			float num2 = Time.unscaledTime % num / num;
			float num3 = Mathf.Min(220f, rect.width * 0.4f);
			float num4 = Mathf.Lerp(rect.x - num3 * 0.5f, rect.x + rect.width + num3 * 0.5f, num2);
			GUI.color = new Color(GoldLight.r, GoldLight.g, GoldLight.b, 0.9f);
			GUI.DrawTexture(new Rect(num4 - num3 * 0.5f, rect.y - 2f, num3, 7f), (Texture)(object)_tDot);
			GUI.color = Color.white;
		}
	}

	private void DrawWindowGlow()
	{
		if ((int)Event.current.type == 7)
		{
			float num = Mathf.Sin(Time.unscaledTime * 0.35f) * 30f;
			GUI.color = new Color(Gold.r, Gold.g, Gold.b, 0.1f);
			GUI.DrawTexture(new Rect(-120f + num, -140f, 520f, 380f), (Texture)(object)_tGlow);
			GUI.color = new Color(GoldLight.r, GoldLight.g, GoldLight.b, 0.05f);
			GUI.DrawTexture(new Rect(20f - num, 260f, 520f, 380f), (Texture)(object)_tGlow);
			GUI.color = Color.white;
		}
	}

	private void DrawCoin(Rect r)
	{
		GUI.color = GoldDark;
		GUI.DrawTexture(r, (Texture)(object)_tDisc);
		GUI.color = Gold;
		GUI.DrawTexture(new Rect(r.x + 1.5f, r.y + 1.5f, r.width - 3f, r.height - 3f), (Texture)(object)_tDisc);
		GUI.color = new Color(GoldLight.r, GoldLight.g, GoldLight.b, 0.8f);
		GUI.DrawTexture(new Rect(r.x + r.width * 0.26f, r.y + r.height * 0.16f, r.width * 0.34f, r.height * 0.26f), (Texture)(object)_tDisc);
		GUI.color = Color.white;
	}

	private void DrawGoldBadge(Rect r, int amount)
	{
		Rect r2 = new Rect(r.x, r.y + (r.height - 20f) * 0.5f, 20f, 20f);
		DrawCoin(r2);
		GUI.Label(new Rect(r2.xMax + 6f, r.y, r.width - 26f, r.height), "<b>" + FormatGold(amount) + "</b>", _stGoldText);
	}

	private bool MiniToggle(string label, bool value)
	{
		return MiniToggle(label, value, enabled: true);
	}

	private bool MiniToggle(string label, bool value, bool enabled)
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 26f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		Event current = Event.current;
		bool flag = enabled && rect.Contains(current.mousePosition);
		if ((enabled && (int)current.type == 0 && current.button == 0) & flag)
		{
			value = !value;
			current.Use();
		}
		Rect val = new Rect(rect.x + 2f, rect.y + 4f, 18f, 18f);
		float num = (enabled ? 1f : 0.4f);
		GUI.color = (value ? new Color(Gold.r, Gold.g, Gold.b, num) : new Color(0.04f, 0.06f, 0.11f, num));
		GUI.Box(val, GUIContent.none, _stSolid);
		GUI.color = (value ? new Color(GoldLight.r, GoldLight.g, GoldLight.b, num) : new Color(Gold.r, Gold.g, Gold.b, (flag ? 0.9f : 0.5f) * num));
		GUI.DrawTexture(new Rect(val.x, val.y, val.width, 1.5f), (Texture)(object)Texture2D.whiteTexture);
		GUI.DrawTexture(new Rect(val.x, val.yMax - 1.5f, val.width, 1.5f), (Texture)(object)Texture2D.whiteTexture);
		GUI.DrawTexture(new Rect(val.x, val.y, 1.5f, val.height), (Texture)(object)Texture2D.whiteTexture);
		GUI.DrawTexture(new Rect(val.xMax - 1.5f, val.y, 1.5f, val.height), (Texture)(object)Texture2D.whiteTexture);
		if (value)
		{
			GUI.color = new Color(TextOnGold.r, TextOnGold.g, TextOnGold.b, num);
			GUI.Box(new Rect(val.x + 5f, val.y + 5f, 8f, 8f), GUIContent.none, _stSolid);
		}
		GUI.color = new Color(1f, 1f, 1f, enabled ? 1f : 0.45f);
		GUI.Label(new Rect(rect.x + 28f, rect.y, rect.width - 28f, rect.height), label, _stRowText);
		GUI.color = Color.white;
		return value;
	}

	private float MiniSlider(string label, string valueText, float value, float min, float max, bool integer)
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 20f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		GUI.Label(rect, label, _stRowText);
		GUI.Label(rect, "<b>" + valueText + "</b>", _stRowTextRight);
		Rect rect2 = GUILayoutUtility.GetRect(10f, 24f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		Rect track = new Rect(rect2.x + 8f, rect2.y + 9f, rect2.width - 16f, 6f);
		value = SliderControl(rect2, track, value, min, max, integer, curve: false);
		DrawSliderVisual(rect2, track, Mathf.InverseLerp(min, max, value));
		return value;
	}

	private float SliderControl(Rect hit, Rect track, float value, float min, float max, bool integer, bool curve)
	{
		int controlID = GUIUtility.GetControlID((FocusType)2);
		Event current = Event.current;
		EventType typeForControl = current.GetTypeForControl(controlID);
		switch ((int)typeForControl)
		{
		case 0:
			if (current.button == 0 && hit.Contains(current.mousePosition))
			{
				GUIUtility.hotControl = controlID;
				value = SliderValue(track, current.mousePosition.x, min, max, integer, curve);
				current.Use();
			}
			break;
		case 3:
			if (GUIUtility.hotControl == controlID)
			{
				value = SliderValue(track, current.mousePosition.x, min, max, integer, curve);
				current.Use();
			}
			break;
		case 1:
			if (GUIUtility.hotControl == controlID)
			{
				GUIUtility.hotControl = 0;
				current.Use();
			}
			break;
		}
		return value;
	}

	private void DrawSliderVisual(Rect r, Rect track, float t)
	{
		t = Mathf.Clamp01(t);
		GUI.color = new Color(0f, 0f, 0f, 0.5f);
		GUI.Box(track, GUIContent.none, _stThin);
		GUI.color = new Color(Gold.r, Gold.g, Gold.b, 0.3f);
		GUI.Box(new Rect(track.x, track.y + track.height - 1f, track.width, 1f), GUIContent.none, _stThin);
		GUI.color = Gold;
		GUI.Box(new Rect(track.x, track.y, Mathf.Max(6f, track.width * t), track.height), GUIContent.none, _stThin);
		float num = track.x + track.width * t;
		GUI.color = GoldDark;
		GUI.Box(new Rect(num - 9f, r.y + r.height * 0.5f - 9f, 18f, 18f), GUIContent.none, _stSolid);
		GUI.color = GoldLight;
		GUI.Box(new Rect(num - 7f, r.y + r.height * 0.5f - 7f, 14f, 14f), GUIContent.none, _stSolid);
		GUI.color = Color.white;
	}

	private static float SliderValue(Rect track, float mouseX, float min, float max, bool integer, bool curve)
	{
		float num = Mathf.Clamp01((mouseX - track.x) / Mathf.Max(1f, track.width));
		if (curve)
		{
			num *= num;
		}
		float num2 = Mathf.Lerp(min, max, num);
		if (!integer)
		{
			return num2;
		}
		return Mathf.Round(num2);
	}

	private void StatBar(string label, string valueText, float fraction, Color color)
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 20f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		GUI.Label(rect, label, _stRowText);
		GUI.Label(rect, "<b>" + valueText + "</b>", _stRowTextRight);
		Rect rect2 = GUILayoutUtility.GetRect(10f, 12f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		GUI.color = new Color(0f, 0f, 0f, 0.45f);
		GUI.Box(rect2, GUIContent.none, _stSolid);
		if (fraction > 0.001f)
		{
			GUI.color = color;
			GUI.Box(new Rect(rect2.x, rect2.y, Mathf.Max(12f, rect2.width * Mathf.Clamp01(fraction)), rect2.height), GUIContent.none, _stSolid);
			GUI.color = new Color(1f, 1f, 1f, 0.22f);
			GUI.Box(new Rect(rect2.x + 2f, rect2.y + 1f, Mathf.Max(8f, rect2.width * Mathf.Clamp01(fraction) - 4f), 3f), GUIContent.none, _stThin);
		}
		GUI.color = Color.white;
	}

	private void StatLine(string label, string valueText)
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 22f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		GUI.Label(rect, label, _stRowText);
		GUI.Label(rect, "<b>" + valueText + "</b>", _stRowTextRight);
	}

	private void DrawBadge(Rect r, int level)
	{
		GUI.color = new Color(1f, 1f, 1f, 0.9f);
		GUI.Box(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), GUIContent.none, _stSolid);
		GUI.color = (Color)((level > 0) ? LevelColor(level) : new Color(0.35f, 0.4f, 0.48f));
		GUI.Box(r, GUIContent.none, _stSolid);
		GUI.color = Color.white;
		GUI.Label(r, (level > 0) ? level.ToString() : "—", _stBadgeText);
	}

	private void DrawLevelPicker()
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 38f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		float num = 4f;
		float num2 = (rect.width - num * 9f) / 10f;
		Event current = Event.current;
		for (int i = 1; i <= 10; i++)
		{
			Rect val = new Rect(rect.x + (float)(i - 1) * (num2 + num), rect.y + 3f, num2, rect.height - 6f);
			bool flag = val.Contains(current.mousePosition);
			if (((int)current.type == 0 && current.button == 0) & flag)
			{
				_level = i;
				current.Use();
			}
			Color val2 = LevelColor(i);
			bool flag2 = _level == i;
			if (flag2)
			{
				GUI.color = GoldLight;
				GUI.Box(new Rect(val.x - 3f, val.y - 3f, val.width + 6f, val.height + 6f), GUIContent.none, _stSolid);
			}
			float num3 = ((flag | flag2) ? 1f : 0.74f);
			GUI.color = new Color(val2.r * num3, val2.g * num3, val2.b * num3, 1f);
			GUI.Box(val, GUIContent.none, _stSolid);
			GUI.color = new Color(1f, 1f, 1f, flag2 ? 0.3f : 0.16f);
			GUI.Box(new Rect(val.x + 2f, val.y + 2f, val.width - 4f, 4f), GUIContent.none, _stThin);
			GUI.color = Color.white;
			GUI.Label(val, i.ToString(), _stChipText);
		}
	}

	private void ToolButton(string label, ToolMode mode, float width)
	{
		if (GUILayout.Button(label, (_tool == mode) ? _stTabSel : _stTab, new GUILayoutOption[2]
		{
			GUILayout.Width(width),
			GUILayout.Height(32f)
		}))
		{
			if ((_tool == ToolMode.Brush || _tool == ToolMode.Eraser) && mode != _tool && _stroking)
			{
				EndStroke();
			}
			_tool = mode;
			_estNext = 0f;
		}
	}

	private void DrawPanel(int id)
	{
		DrawWindowGlow();
		GUILayout.BeginHorizontal(new GUILayoutOption[1] { GUILayout.Height(40f) });
		GUILayout.BeginVertical(Array.Empty<GUILayoutOption>());
		GUILayout.Label(T("title").ToUpperInvariant(), _stTitle, new GUILayoutOption[1] { GUILayout.Height(24f) });
		GUILayout.Label(TF("subtitle", _cfgHotkey.Value), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
		GUILayout.FlexibleSpace();
		if (GUILayout.Button(LangShort[_lang], _stBtn, new GUILayoutOption[2]
		{
			GUILayout.Width(54f),
			GUILayout.Height(28f)
		}))
		{
			SetLanguage((_lang + 1) % LangCodes.Length);
		}
		if (GUILayout.Button("X", _stBtn, new GUILayoutOption[2]
		{
			GUILayout.Width(32f),
			GUILayout.Height(28f)
		}))
		{
			ClosePanel();
		}
		GUILayout.EndHorizontal();
		DrawGoldLine();
		GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
		TabButton(T("tabBuild"), PanelTab.Build);
		TabButton(T("tabOverview"), PanelTab.Overview);
		TabButton(T("tabEconomy"), PanelTab.Economy);
		TabButton(T("tabBalance"), PanelTab.Balance);
		TabButton(T("tabSettings"), PanelTab.Settings);
		GUILayout.EndHorizontal();
		GUILayout.Space(4f);
		switch (_tab)
		{
		case PanelTab.Build:
			DrawBuildTab();
			break;
		case PanelTab.Overview:
			DrawOverviewTab();
			break;
		case PanelTab.Economy:
			DrawEconomyTab();
			break;
		case PanelTab.Balance:
			DrawBalanceTab();
			break;
		default:
			DrawSettingsTab();
			break;
		}
		string text = "";
		if (!string.IsNullOrEmpty(_msg) && Time.unscaledTime - _msgTime < 8f)
		{
			Color32 val = (Color32)(_msgColor);
			text = "<color=#" + val.r.ToString("X2") + val.g.ToString("X2") + val.b.ToString("X2") + ">" + _msg + "</color>";
		}
		GUILayout.Label(text, _stText, new GUILayoutOption[1] { GUILayout.Height(38f) });
		GUI.DragWindow(new Rect(0f, 0f, 420f, 56f));
	}

	private void TabButton(string label, PanelTab tab)
	{
		if (GUILayout.Button(label.ToUpperInvariant(), (_tab == tab) ? _stTabSel : _stTab, new GUILayoutOption[2]
		{
			GUILayout.Height(30f),
			GUILayout.ExpandWidth(true)
		}))
		{
			_tab = tab;
		}
	}

	private void DrawBuildTab()
	{
		Nation selected = GetSelected();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		if (selected != null)
		{
			_statByNation.TryGetValue(((NationBase)selected).id, out var value);
			int num = 0;
			try
			{
				num = ((selected.tiles != null) ? selected.tiles.Count : 0);
			}
			catch
			{
			}
			GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
			Rect rect = GUILayoutUtility.GetRect(22f, 22f, new GUILayoutOption[2]
			{
				GUILayout.Width(22f),
				GUILayout.Height(22f)
			});
			GUI.color = selected.DisplayColor;
			GUI.Box(rect, GUIContent.none, _stSolid);
			GUI.color = Color.white;
			GUILayout.Space(8f);
			GUILayout.BeginVertical(Array.Empty<GUILayoutOption>());
			GUILayout.Label("<b>" + ((NationBase)selected).name + "</b>", _stText, Array.Empty<GUILayoutOption>());
			string text = TF("tilesInfo", num);
			text = ((value == null || value.Count <= 0) ? (text + T("tilesNone")) : (text + TF("tilesFort", value.Count, ((float)value.Sum / (float)value.Count).ToString("0.0"))));
			GUILayout.Label(text, _stSub, Array.Empty<GUILayoutOption>());
			GUILayout.EndVertical();
			GUILayout.FlexibleSpace();
			Rect rect2 = GUILayoutUtility.GetRect(116f, 24f, new GUILayoutOption[2]
			{
				GUILayout.Width(116f),
				GUILayout.Height(24f)
			});
			DrawGoldBadge(rect2, selected.StoredBns);
			GUILayout.EndHorizontal();
		}
		else
		{
			GUILayout.Label(T("noSelCard"), _stSub, Array.Empty<GUILayoutOption>());
		}
		GUILayout.EndVertical();
		SectionLabel(T("secLevel"));
		DrawLevelPicker();
		GUILayout.BeginHorizontal(_stCard, Array.Empty<GUILayoutOption>());
		Rect rect3 = GUILayoutUtility.GetRect(58f, 58f, new GUILayoutOption[2]
		{
			GUILayout.Width(58f),
			GUILayout.Height(58f)
		});
		DrawBadge(rect3, _level);
		GUILayout.Space(12f);
		GUILayout.BeginVertical(Array.Empty<GUILayoutOption>());
		GUILayout.Label("<color=" + LevelHex(_level) + ">" + LevelName(_level) + "</color>", _stLevelName, Array.Empty<GUILayoutOption>());
		GUILayout.Label(LevelHint(_level), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.Space(2f);
		float num2 = AbsorbChance(_level);
		StatBar(T("statChance"), Mathf.RoundToInt(num2 * 100f) + "%", num2, LevelColor(_level));
		StatBar(T("statDur"), "+" + HealthBonus(_level), (float)HealthBonus(_level) / 5f, LevelColor(_level));
		StatLine(T("statCost"), MoneyText(UpgradeCost(0, _level)));
		GUILayout.EndVertical();
		GUILayout.EndHorizontal();
		SectionLabel(T("secTool"));
		float width = 73.6f;
		GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
		ToolButton(T("toolView"), ToolMode.View, width);
		ToolButton(T("toolBrush"), ToolMode.Brush, width);
		ToolButton(T("toolEraser"), ToolMode.Eraser, width);
		ToolButton(T("toolBorder"), ToolMode.Border, width);
		ToolButton(T("toolCountry"), ToolMode.Country, width);
		GUILayout.EndHorizontal();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		switch (_tool)
		{
		case ToolMode.View:
			GUILayout.Label(T("hintView"), _stSub, Array.Empty<GUILayoutOption>());
			break;
		case ToolMode.Brush:
			_brushRadius = Mathf.RoundToInt(MiniSlider(T("brushSize"), TF("cells", 2 * _brushRadius + 1), _brushRadius, 0f, 8f, integer: true));
			if (selected == null)
			{
				GUILayout.Label(T("brushNoSel"), _stSub, Array.Empty<GUILayoutOption>());
				break;
			}
			GUILayout.Label(TF("brushHint", ((NationBase)selected).name) + " " + T("raiseHint"), _stSub, Array.Empty<GUILayoutOption>());
			break;
		case ToolMode.Eraser:
			_brushRadius = Mathf.RoundToInt(MiniSlider(T("brushSize"), TF("cells", 2 * _brushRadius + 1), _brushRadius, 0f, 8f, integer: true));
			if (selected == null)
			{
				GUILayout.Label(T("brushNoSel"), _stSub, Array.Empty<GUILayoutOption>());
				break;
			}
			GUILayout.Label(TF("eraserHint", ((NationBase)selected).name), _stSub, Array.Empty<GUILayoutOption>());
			break;
		case ToolMode.Border:
		{
			_borderDepth = Mathf.RoundToInt(MiniSlider(T("borderDepth"), TF("cells", _borderDepth), _borderDepth, 1f, 8f, integer: true));
			bool flag = MiniToggle(T("borderEnemies"), _borderOnlyEnemies);
			if (flag != _borderOnlyEnemies)
			{
				_borderOnlyEnemies = flag;
				_estNext = 0f;
			}
			DrawEstimate(selected);
			GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
			if (GUILayout.Button(T("btnBorderBuild"), _stBtnGold, new GUILayoutOption[1] { GUILayout.Height(34f) }))
			{
				RunBorder(erase: false);
			}
			if (GUILayout.Button(T("btnBorderRemove"), _stBtnDanger, new GUILayoutOption[1] { GUILayout.Height(34f) }))
			{
				RunBorder(erase: true);
			}
			GUILayout.EndHorizontal();
			GUILayout.Label(T("borderHint"), _stSub, Array.Empty<GUILayoutOption>());
			break;
		}
		default:
			DrawEstimate(selected);
			GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
			if (GUILayout.Button(T("btnCountryBuild"), _stBtnGold, new GUILayoutOption[1] { GUILayout.Height(34f) }))
			{
				RunCountry(erase: false);
			}
			if (GUILayout.Button(T("btnCountryRemove"), _stBtnDanger, new GUILayoutOption[1] { GUILayout.Height(34f) }))
			{
				RunCountry(erase: true);
			}
			GUILayout.EndHorizontal();
			GUILayout.Label(T("countryHint"), _stSub, Array.Empty<GUILayoutOption>());
			break;
		}
		GUILayout.EndVertical();
		GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
		GUI.enabled = _undo != null && _undo.Count > 0;
		if (GUILayout.Button(T("undo"), _stBtn, new GUILayoutOption[1] { GUILayout.Height(30f) }))
		{
			RestoreUndo(_undo);
			_undo = null;
			Say(T("undone"), MsgOk);
		}
		GUI.enabled = _forts.Count > 0;
		if (GUILayout.Button(_clearArmed ? T("clearSure") : T("clearAll"), _clearArmed ? _stBtnDanger : _stBtn, new GUILayoutOption[1] { GUILayout.Height(30f) }))
		{
			if (!_clearArmed)
			{
				_clearArmed = true;
				_clearArmedTime = Time.unscaledTime;
			}
			else
			{
				ClearEverything();
			}
		}
		GUI.enabled = true;
		GUILayout.EndHorizontal();
	}

	private void DrawEstimate(Nation selected)
	{
		string text;
		if (selected == null || !_estValid)
		{
			text = " ";
		}
		else if (_estCount == 0)
		{
			text = "<color=#9AA7B8>" + T("estNone") + "</color>";
		}
		else
		{
			text = TF("estLine", _estCount, MoneyText(_estCost));
			if (_cfgCharge.Value && _estCost > selected.StoredBns)
			{
				text = "<color=#EB5757>" + text + "  ·  " + T("estShort") + "</color>";
			}
		}
		GUILayout.Label(text, _stText, new GUILayoutOption[1] { GUILayout.Height(22f) });
	}

	private void RunBorder(bool erase)
	{
		Nation selected = GetSelected();
		if (selected == null)
		{
			Say(T("needSel"), MsgWarn);
			return;
		}
		Dictionary<int, FortData> undo = new Dictionary<int, FortData>();
		BatchStats stats = new BatchStats();
		List<LandTile> tiles = CollectBorderTiles(selected, _borderDepth, _borderOnlyEnemies, fillRest: false);
		ApplyToTiles(tiles, (!erase) ? _level : 0, undo, stats);
		SetUndo(undo, stats, selected);
		_estNext = 0f;
		ReportBatch(selected, stats, erase, border: true);
	}

	private void RunCountry(bool erase)
	{
		Nation selected = GetSelected();
		if (selected == null)
		{
			Say(T("needSel"), MsgWarn);
			return;
		}
		Dictionary<int, FortData> undo = new Dictionary<int, FortData>();
		BatchStats stats = new BatchStats();
		List<LandTile> tiles = CollectCountryTiles(selected);
		ApplyToTiles(tiles, (!erase) ? _level : 0, undo, stats);
		SetUndo(undo, stats, selected);
		_estNext = 0f;
		ReportBatch(selected, stats, erase, border: false);
	}

	private void ReportBatch(Nation nation, BatchStats stats, bool erase, bool border)
	{
		if (stats.Changed == 0)
		{
			Plugin plugin = this;
			string text;
			if (stats.Unaffordable > 0)
			{
				text = T("noMoney");
			}
			else
			{
				text = (border ? T("borderNothing") : T("nothing"));
			}
			plugin.Say(text, (stats.Unaffordable > 0) ? MsgBad : MsgWarn);
			return;
		}
		string text2;
		if (erase)
		{
			text2 = TF("removedFmt", ((NationBase)nation).name, stats.Changed);
		}
		else
		{
			text2 = ((!border) ? TF("countryBuilt", ((NationBase)nation).name, stats.Changed, _level) : TF("borderBuilt", ((NationBase)nation).name, stats.Changed));
		}
		Say(text2 + MoneySuffix(stats), (stats.Unaffordable > 0) ? MsgWarn : MsgOk);
	}

	private void ClearEverything()
	{
		_clearArmed = false;
		Dictionary<int, FortData> dictionary = new Dictionary<int, FortData>();
		foreach (KeyValuePair<int, FortData> fort in _forts)
		{
			dictionary[fort.Key] = fort.Value.Clone();
			LandTile val = TileOfKey(fort.Key);
			if (val != null)
			{
				SetHealth(val, Math.Min(GetHealth(val), fort.Value.BaseHealth));
			}
		}
		_forts.Clear();
		_undo = dictionary;
		_undoRefund = 0;
		_dirty = true;
		_overlayDirty = true;
		Say(T("cleared"), MsgWarn);
	}

	private void DrawOverviewTab()
	{
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		GUILayout.Label(TF("ovTotal", _statTotal.ToString("N0")), _stText, Array.Empty<GUILayoutOption>());
		GUILayout.Label(TF("ovRepelled", _repelled.ToString("N0")), _stText, Array.Empty<GUILayoutOption>());
		if (_cfgMaint.Value)
		{
			GUILayout.Label(TF("ovMaint", FormatGold(Mathf.RoundToInt((float)_statMaintTotal))), _stText, Array.Empty<GUILayoutOption>());
		}
		if (AiActive)
		{
			GUILayout.Label(TF("aiStats", _aiBuilt.ToString("N0"), FormatGold(_aiSpent), _aiPlans.ToString("N0")), _stText, Array.Empty<GUILayoutOption>());
		}
		GUILayout.EndVertical();
		SectionLabel(T("secDist"));
		int num = 1;
		for (int i = 1; i <= 10; i++)
		{
			num = Math.Max(num, _statLevels[i]);
		}
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		for (int num2 = 10; num2 >= 1; num2--)
		{
			Rect rect = GUILayoutUtility.GetRect(10f, 22f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
			Rect val = new Rect(rect.x, rect.y + 2f, 44f, 18f);
			GUI.color = LevelColor(num2);
			GUI.Box(val, GUIContent.none, _stSolid);
			GUI.color = Color.white;
			GUI.Label(val, TF("lvShort", num2), _stChipSmall);
			float num3 = rect.x + 52f;
			float num4 = rect.width - 52f - 70f;
			Rect val2 = new Rect(num3, rect.y + 5f, num4, 12f);
			GUI.color = new Color(0f, 0f, 0f, 0.45f);
			GUI.Box(val2, GUIContent.none, _stSolid);
			if (_statLevels[num2] > 0)
			{
				GUI.color = LevelColor(num2);
				GUI.Box(new Rect(val2.x, val2.y, Mathf.Max(12f, val2.width * (float)_statLevels[num2] / (float)num), val2.height), GUIContent.none, _stSolid);
			}
			GUI.color = Color.white;
			GUI.Label(new Rect(rect.xMax - 66f, rect.y, 66f, rect.height), _statLevels[num2].ToString("N0"), _stRowTextRight);
		}
		GUILayout.EndVertical();
		SectionLabel(T("secLeaders"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		int num5 = Math.Min(8, _statSorted.Count);
		if (num5 == 0)
		{
			GUILayout.Label(T("noForts"), _stSub, Array.Empty<GUILayoutOption>());
		}
		for (int j = 0; j < num5; j++)
		{
			NStat nStat = _statSorted[j];
			Rect rect2 = GUILayoutUtility.GetRect(10f, 24f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
			Rect val3 = new Rect(rect2.x, rect2.y + 5f, 14f, 14f);
			GUI.color = nStat.Col;
			GUI.Box(val3, GUIContent.none, _stSolid);
			GUI.color = Color.white;
			string text = (string.IsNullOrEmpty(nStat.Name) ? TF("countryNum", nStat.Id) : nStat.Name);
			GUI.Label(new Rect(rect2.x + 22f, rect2.y, rect2.width * 0.45f, rect2.height), text, _stRowText);
			GUI.Label(new Rect(rect2.x + rect2.width * 0.45f, rect2.y, rect2.width * 0.55f, rect2.height), TF("leaderRow", nStat.Count.ToString("N0"), ((float)nStat.Sum / (float)nStat.Count).ToString("0.0"), nStat.Max), _stRowTextRight);
		}
		GUILayout.EndVertical();
	}

	private void DrawEconomyTab()
	{
		Nation selected = GetSelected();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		if (selected == null)
		{
			GUILayout.Label(T("ecoNoSel"), _stSub, Array.Empty<GUILayoutOption>());
		}
		else
		{
			GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
			GUILayout.Label("<b>" + ((NationBase)selected).name + "</b>", _stText, Array.Empty<GUILayoutOption>());
			GUILayout.FlexibleSpace();
			Rect rect = GUILayoutUtility.GetRect(130f, 26f, new GUILayoutOption[2]
			{
				GUILayout.Width(130f),
				GUILayout.Height(26f)
			});
			DrawGoldBadge(rect, selected.StoredBns);
			GUILayout.EndHorizontal();
			if (TryGetIncome(selected, out var income))
			{
				GUILayout.Label(TF("ecoIncome", (income >= 0) ? ("+" + income) : income.ToString()), _stSub, Array.Empty<GUILayoutOption>());
			}
			_statByNation.TryGetValue(((NationBase)selected).id, out var value);
			if (_cfgMaint.Value)
			{
				int value2 = ((value != null) ? Mathf.RoundToInt((float)value.Maint) : 0);
				GUILayout.Label(TF("ecoMaintMonthly", FormatGold(value2)), _stSub, Array.Empty<GUILayoutOption>());
			}
		}
		GUILayout.EndVertical();
		SectionLabel(T("secEconomy"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		_cfgCharge.Value = MiniToggle(T("setCharge"), _cfgCharge.Value);
		_cfgMaint.Value = MiniToggle(T("setMaint"), _cfgMaint.Value);
		bool value3 = _cfgCharge.Value;
		bool value4 = _cfgAi.Value & value3;
		bool flag = MiniToggle(T("setAi"), value4, value3);
		if (value3 && flag != _cfgAi.Value)
		{
			_cfgAi.Value = flag;
		}
		if (!value3)
		{
			GUILayout.Label("<color=#F0C060>" + T("aiNeedsCharge") + "</color>", _stSub, Array.Empty<GUILayoutOption>());
		}
		if (value3 && _cfgAi.Value)
		{
			float value5 = _cfgAiRate.Value;
			float num = MiniSlider(T("setAiRate"), AiRateText(value5), value5, 0.25f, 4f, integer: false);
			if (Math.Abs(num - value5) > 0.001f)
			{
				_cfgAiRate.Value = Mathf.Round(num * 20f) / 20f;
			}
		}
		if (value3 && _cfgAi.Value)
		{
			int value6 = _cfgAiMaxLevel.Value;
			int num2 = Mathf.RoundToInt(MiniSlider(T("setAiMax"), TF("lvShort", value6), value6, 1f, 10f, integer: true));
			if (num2 != value6)
			{
				_cfgAiMaxLevel.Value = Mathf.Clamp(num2, 1, 10);
			}
			float value7 = _cfgAiLineRate.Value;
			float num3 = MiniSlider(T("setAiLines"), (value7 < 0.05f) ? T("rateOff") : AiRateText(value7), value7, 0f, 4f, integer: false);
			if (Math.Abs(num3 - value7) > 0.001f)
			{
				_cfgAiLineRate.Value = Mathf.Round(num3 * 20f) / 20f;
			}
		}
		float value8 = _cfgCostScale.Value;
		float num4 = MiniSlider(T("setCostScale"), Mathf.RoundToInt(value8 * 100f) + "%", value8, 0.25f, 4f, integer: false);
		if (Math.Abs(num4 - value8) > 0.001f)
		{
			_cfgCostScale.Value = Mathf.Round(num4 * 20f) / 20f;
		}
		_cfgRefund.Value = MiniToggle(T("setRefund"), _cfgRefund.Value);
		if (_cfgRefund.Value)
		{
			float value9 = _cfgRefundPct.Value;
			float num5 = MiniSlider(T("setRefundPct"), Mathf.RoundToInt(value9 * 100f) + "%", value9, 0f, 1f, integer: false);
			if (Math.Abs(num5 - value9) > 0.001f)
			{
				_cfgRefundPct.Value = Mathf.Round(num5 * 20f) / 20f;
			}
		}
		GUILayout.EndVertical();
		SectionLabel(T("secCosts"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		Rect rect2 = GUILayoutUtility.GetRect(10f, 20f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		GUI.Label(new Rect(rect2.x + 52f, rect2.y, 100f, rect2.height), "<color=#9AA7B8>" + T("ecoColCost") + "</color>", _stRowText);
		GUI.Label(new Rect(rect2.x + 160f, rect2.y, 100f, rect2.height), "<color=#9AA7B8>" + T("ecoColStep") + "</color>", _stRowText);
		GUI.Label(new Rect(rect2.x + 260f, rect2.y, rect2.width - 260f, rect2.height), "<color=#9AA7B8>" + T("ecoColUpkeep") + "</color>", _stRowText);
		for (int i = 1; i <= 10; i++)
		{
			Rect rect3 = GUILayoutUtility.GetRect(10f, 22f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
			Rect val = new Rect(rect3.x, rect3.y + 2f, 44f, 18f);
			GUI.color = LevelColor(i);
			GUI.Box(val, GUIContent.none, _stSolid);
			GUI.color = Color.white;
			GUI.Label(val, TF("lvShort", i), _stChipSmall);
			GUI.Label(new Rect(rect3.x + 52f, rect3.y, 100f, rect3.height), "<b>" + FormatGold(UpgradeCost(0, i)) + "</b>", _stRowText);
			GUI.Label(new Rect(rect3.x + 160f, rect3.y, 100f, rect3.height), (i == 1) ? "—" : ("+" + FormatGold(UpgradeCost(i - 1, i))), _stRowText);
			GUI.Label(new Rect(rect3.x + 260f, rect3.y, rect3.width - 260f, rect3.height), (MaintPerTile(i) * 100f).ToString("0.0"), _stRowText);
		}
		GUILayout.Label(T("costLegend"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		GUILayout.Label(T("maintHow"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.Space(4f);
		GUILayout.Label(T("aiHow"), _stSub, Array.Empty<GUILayoutOption>());
		if (AiActive)
		{
			GUILayout.Space(4f);
			GUILayout.Label(TF("aiStats", _aiBuilt.ToString("N0"), FormatGold(_aiSpent), _aiPlans.ToString("N0")), _stText, Array.Empty<GUILayoutOption>());
		}
		GUILayout.EndVertical();
	}

	private string AiRateText(float rate)
	{
		string text;
		if (rate < 0.6f)
		{
			text = T("rateLow");
		}
		else if (rate < 1.4f)
		{
			text = T("rateNormal");
		}
		else
		{
			text = ((rate < 2.5f) ? T("rateHigh") : T("rateMax"));
		}
		return "×" + rate.ToString("0.0#") + " · " + text;
	}

	private void DrawBalanceTab()
	{
		SectionLabel(T("secPresets"));
		GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
		for (int i = 0; i < BalancePresets.Length; i++)
		{
			bool flag = IsPresetActive(i);
			if (GUILayout.Button(T(PresetKeys[i]), flag ? _stTabSel : _stTab, new GUILayoutOption[2]
			{
				GUILayout.Height(30f),
				GUILayout.ExpandWidth(true)
			}))
			{
				ApplyPreset(i);
			}
		}
		GUILayout.EndHorizontal();
		SectionLabel(T("secBreakthrough"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		for (int j = 1; j <= 10; j++)
		{
			LeakSlider(j);
		}
		GUILayout.Label(T("balHint"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		float value = _cfgBonus.Value;
		float num = MiniSlider(T("balBonus"), value.ToString("0.00"), value, 0f, 1f, integer: false);
		if (Math.Abs(num - value) > 0.001f)
		{
			_cfgBonus.Value = Mathf.Round(num * 20f) / 20f;
			ApplyBalance();
		}
		GUILayout.Label(T("balBonusHint"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		_cfgRemoveOnCapture.Value = MiniToggle(T("setRemoveOnCapture"), _cfgRemoveOnCapture.Value);
		GUILayout.EndVertical();
		SectionLabel(T("secWear"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		_cfgWear.Value = MiniToggle(T("setWear"), _cfgWear.Value);
		if (_cfgWear.Value)
		{
			float value2 = _cfgWearRate.Value;
			float num2 = MiniSlider(T("setWearRate"), "×" + value2.ToString("0.0#"), value2, 0.25f, 4f, integer: false);
			if (Math.Abs(num2 - value2) > 0.001f)
			{
				_cfgWearRate.Value = Mathf.Round(num2 * 20f) / 20f;
			}
		}
		GUILayout.Label(T("wearHow"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
	}

	private bool IsPresetActive(int preset)
	{
		for (int i = 1; i <= 10; i++)
		{
			if (Math.Abs(_cfgLeak[i].Value - BalancePresets[preset][i]) > 0.0006f)
			{
				return false;
			}
		}
		return true;
	}

	private void ApplyPreset(int preset)
	{
		for (int i = 1; i <= 10; i++)
		{
			_cfgLeak[i].Value = BalancePresets[preset][i];
		}
		ApplyBalance();
		Say(T(PresetKeys[preset]), MsgOk);
	}

	private void LeakSlider(int level)
	{
		Rect rect = GUILayoutUtility.GetRect(10f, 24f, new GUILayoutOption[1] { GUILayout.ExpandWidth(true) });
		Rect val = new Rect(rect.x, rect.y + 3f, 44f, 18f);
		GUI.color = LevelColor(level);
		GUI.Box(val, GUIContent.none, _stSolid);
		GUI.color = Color.white;
		GUI.Label(val, TF("lvShort", level), _stChipSmall);
		float num = 60f;
		Rect track = new Rect(rect.x + 56f, rect.y + 9f, rect.width - 56f - num - 12f, 6f);
		Rect val2 = new Rect(track.x - 8f, rect.y, track.width + 16f, rect.height);
		float value = _cfgLeak[level].Value;
		float num2 = SliderControl(val2, track, value, 0f, 1f, integer: false, curve: true);
		num2 = Mathf.Round(num2 * 1000f) / 1000f;
		if (Math.Abs(num2 - value) > 0.0004f)
		{
			_cfgLeak[level].Value = Mathf.Clamp01(num2);
			ApplyBalance();
			value = _cfgLeak[level].Value;
		}
		DrawSliderVisual(val2, track, Mathf.Sqrt(Mathf.Clamp01(value)));
		string text = ((value < 0.1f) ? ((value * 100f).ToString("0.0") + "%") : (Mathf.RoundToInt(value * 100f) + "%"));
		GUI.Label(new Rect(rect.xMax - num, rect.y, num, rect.height), "<b>" + text + "</b>", _stRowTextRight);
	}

	private void DrawSettingsTab()
	{
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		GUILayout.Label(T("setLanguage"), _stSection, Array.Empty<GUILayoutOption>());
		GUILayout.BeginHorizontal(Array.Empty<GUILayoutOption>());
		for (int i = 0; i < LangCodes.Length; i++)
		{
			if (GUILayout.Button(LangLabels[i], (_lang == i) ? _stTabSel : _stTab, new GUILayoutOption[1] { GUILayout.Height(28f) }))
			{
				SetLanguage(i);
			}
		}
		GUILayout.EndHorizontal();
		GUILayout.Space(6f);
		GUILayout.BeginHorizontal(new GUILayoutOption[1] { GUILayout.Height(30f) });
		GUILayout.Label(T("setHotkey"), _stRowText, Array.Empty<GUILayoutOption>());
		if (GUILayout.Button(_waitingKey ? T("pressKey") : ((object)_cfgHotkey.Value/*cast due to constrained. prefix*/).ToString(), _waitingKey ? _stBtnGold : _stBtn, new GUILayoutOption[2]
		{
			GUILayout.Width(150f),
			GUILayout.Height(28f)
		}))
		{
			_waitingKey = !_waitingKey;
			_waitingMapKey = false;
		}
		GUILayout.EndHorizontal();
		float value = _cfgOpacity.Value;
		float num = MiniSlider(T("setOpacity"), Mathf.RoundToInt(value * 100f) + "%", value, 0.2f, 1f, integer: false);
		if (Math.Abs(num - value) > 0.001f)
		{
			_cfgOpacity.Value = num;
		}
		float value2 = _cfgScale.Value;
		float num2 = MiniSlider(T("setScale"), Mathf.RoundToInt(value2 * 100f) + "%", value2, 0.7f, 1.8f, integer: false);
		if (Math.Abs(num2 - value2) > 0.001f)
		{
			_cfgScale.Value = num2;
		}
		float value3 = _cfgBright.Value;
		float num3 = MiniSlider(T("setBright"), Mathf.RoundToInt(value3 * 100f) + "%", value3, 0.5f, 2.5f, integer: false);
		if (Math.Abs(num3 - value3) > 0.001f)
		{
			_cfgBright.Value = Mathf.Round(num3 * 20f) / 20f;
		}
		_cfgPulse.Value = MiniToggle(T("setPulse"), _cfgPulse.Value);
		_cfgFlash.Value = MiniToggle(T("setFlash"), _cfgFlash.Value);
		_cfgTooltip.Value = MiniToggle(T("setTooltip"), _cfgTooltip.Value);
		_cfgLegend.Value = MiniToggle(T("setLegend"), _cfgLegend.Value);
		_cfgLevelNumbers.Value = MiniToggle(T("setLevelNumbers"), _cfgLevelNumbers.Value);
		GUILayout.BeginHorizontal(new GUILayoutOption[1] { GUILayout.Height(30f) });
		GUILayout.Label(T("setMapKey"), _stRowText, Array.Empty<GUILayoutOption>());
		if (GUILayout.Button(_waitingMapKey ? T("pressKey") : ((object)_cfgMapKey.Value/*cast due to constrained. prefix*/).ToString(), _waitingMapKey ? _stBtnGold : _stBtn, new GUILayoutOption[2]
		{
			GUILayout.Width(150f),
			GUILayout.Height(28f)
		}))
		{
			_waitingMapKey = !_waitingMapKey;
			_waitingKey = false;
		}
		GUILayout.EndHorizontal();
		GUILayout.EndVertical();
		SectionLabel(T("secHow"));
		GUILayout.BeginVertical(_stCard, Array.Empty<GUILayoutOption>());
		GUILayout.Label(T("howText"), _stText, Array.Empty<GUILayoutOption>());
		GUILayout.Space(4f);
		GUILayout.Label(T("howSave"), _stSub, Array.Empty<GUILayoutOption>());
		GUILayout.EndVertical();
	}

	public Plugin()
	{
	}
}
