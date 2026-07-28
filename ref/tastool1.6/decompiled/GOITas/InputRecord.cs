using System;
using System.Text;

namespace GOITas;

public class InputRecord
{
	public InputState _State { get; set; }

	public int Frames { get; set; }

	public int Done { get; set; }

	public int Line { get; set; }

	public int FrameCount { get; set; }

	public float HingeSpeed { get; set; }

	public float SliderSpeed { get; set; }

	public InputRecord()
	{
	}

	public InputRecord(string line, int ln2, int ln3)
	{
		Done = 0;
		SliderSpeed = 0f;
		HingeSpeed = 0f;
		try
		{
			string[] array = line.Split(',');
			int start = 0;
			Frames = ReadFrames(array[0], ref start);
			Line = ln2;
			for (int i = 1; i < array.Length; i++)
			{
				float result;
				switch (array[i].ToUpper().Trim())
				{
				case "HS":
				case "HJ":
				case "HINGESPEED":
				case "HINGEJOINT":
				case "HINGE":
					_State |= InputState.HINGE_SPEED;
					if (float.TryParse(array[i + 1], out result))
					{
						HingeSpeed = result;
					}
					break;
				case "SS":
				case "SJ":
				case "SLIDERSPEED":
				case "SLIDERJOINT":
				case "SLIDER":
					_State |= InputState.SLIDER_SPEED;
					if (float.TryParse(array[i + 1], out result))
					{
						SliderSpeed = result;
					}
					break;
				case "HAS":
					_State |= InputState.HINGE_SPEED;
					_State |= InputState.SLIDER_SPEED;
					if (float.TryParse(array[i + 1], out result))
					{
						HingeSpeed = result;
					}
					if (float.TryParse(array[i + 2], out result))
					{
						SliderSpeed = result;
					}
					break;
				}
			}
		}
		catch (Exception ex)
		{
			Manager.DebugLog("Caught exception in InputRecord ctor: " + ex.ToString() + "\r\n");
		}
	}

	public int ReadFrames(string line, ref int start)
	{
		bool flag = false;
		int num = 0;
		while (start < line.Length)
		{
			char c = line[start];
			if (!flag)
			{
				if (char.IsDigit(c))
				{
					flag = true;
					num = c ^ 0x30;
				}
				else if (c != ' ')
				{
					return num;
				}
			}
			else if (char.IsDigit(c))
			{
				num = ((num >= 9999) ? 9999 : (num * 10 + (c ^ 0x30)));
			}
			else if (c != ' ')
			{
				return num;
			}
			start++;
		}
		return num;
	}

	public bool IsHingeSpeed()
	{
		return HasFlag(_State, InputState.HINGE_SPEED);
	}

	public bool IsSliderSpeed()
	{
		return HasFlag(_State, InputState.SLIDER_SPEED);
	}

	public static bool HasFlag(InputState state, InputState which)
	{
		return (state & which) == which;
	}

	public string StateToStringLegible()
	{
		StringBuilder stringBuilder = new StringBuilder();
		if (IsHingeSpeed())
		{
			stringBuilder.Append(",Hinge");
		}
		if (IsSliderSpeed())
		{
			stringBuilder.Append(",Slider");
		}
		return stringBuilder.ToString();
	}

	public override string ToString()
	{
		if (Frames != 0)
		{
			return Frames.ToString().PadLeft(4, ' ') + StateToStringLegible();
		}
		return string.Empty;
	}

	public string ToOutputNoFrames()
	{
		if (Frames != 0)
		{
			return " " + StateToStringLegible();
		}
		return string.Empty;
	}

	public override bool Equals(object obj)
	{
		if (obj is InputRecord)
		{
			return (InputRecord)obj == this;
		}
		return false;
	}

	public override int GetHashCode()
	{
		return (int)_State ^ Frames;
	}

	public static bool operator ==(InputRecord lhs, InputRecord rhs)
	{
		bool flag = (object)lhs == null;
		bool flag2 = (object)rhs == null;
		if (flag != flag2)
		{
			return false;
		}
		if (flag && flag2)
		{
			return true;
		}
		return lhs._State == rhs._State;
	}

	public static bool operator !=(InputRecord lhs, InputRecord rhs)
	{
		bool flag = (object)lhs == null;
		bool flag2 = (object)rhs == null;
		if (flag != flag2)
		{
			return true;
		}
		if (flag && flag2)
		{
			return false;
		}
		return lhs._State != rhs._State;
	}
}
