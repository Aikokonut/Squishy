using System.IO;
using UnityEngine;

/// <summary>
/// Session debug logger for SquishyDemo (NDJSON).
/// </summary>
public static class SquishyAgentDebug
{
	const string LogPath = @"e:\UnityProjects\Squishy\.cursor\debug-a0ebf1.log";
	const string SessionId = "a0ebf1";
	public static string RunId = "elastic-v1";

	public static void Log(string hypothesisId, string location, string message, string dataJson)
	{
		try
		{
			long ts = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			string line =
				"{\"sessionId\":\"" + SessionId +
				"\",\"runId\":\"" + Escape(RunId) +
				"\",\"hypothesisId\":\"" + Escape(hypothesisId) +
				"\",\"location\":\"" + Escape(location) +
				"\",\"message\":\"" + Escape(message) +
				"\",\"data\":" + (string.IsNullOrEmpty(dataJson) ? "{}" : dataJson) +
				",\"timestamp\":" + ts + "}\n";
			File.AppendAllText(LogPath, line);
		}
		catch
		{
			// ignore logging failures
		}
	}

	static string Escape(string s)
	{
		if (string.IsNullOrEmpty(s))
			return "";
		return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}
}
