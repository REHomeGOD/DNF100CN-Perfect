using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FreshRoot;

public static class PartyUdp
{
	public sealed record UdpEndpoint(byte NetworkType, uint Address0, uint Address1, ushort PortWord, uint NativeSize);

	public const byte DefaultStamina = 100;

	public static UdpEndpoint? ParseReport(byte[] body)
	{
		if (body.Length < 19)
		{
			return null;
		}
		if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(15)) != body.Length - 19)
		{
			return null;
		}
		return new UdpEndpoint(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11)));
	}

	public static byte[] BuildPeers11(IReadOnlyList<(ushort CharId, UdpEndpoint Ep, uint NetworkIdentity, byte Stamina)> peers)
	{
		const int rowSize = 22;
		int count = peers.Count;
		byte[] packet = new byte[1 + count * rowSize];
		packet[0] = (byte)count;
		for (int i = 0; i < count; i++)
		{
			var (charId, endpoint, identity, stamina) = peers[i];
			if (identity == 0)
			{
				throw new InvalidDataException("PARTY_PEER_NETWORK_IDENTITY");
			}
			var row = packet.AsSpan(1 + i * rowSize, rowSize);
			BinaryPrimitives.WriteUInt16LittleEndian(row, charId);
			BinaryPrimitives.WriteUInt32LittleEndian(row[2..], endpoint.Address0);
			BinaryPrimitives.WriteUInt32LittleEndian(row[6..], endpoint.Address1);
			BinaryPrimitives.WriteUInt16LittleEndian(row[10..], endpoint.PortWord);
			BinaryPrimitives.WriteUInt32LittleEndian(row[12..], identity);
			row[16] = endpoint.NetworkType;
			BinaryPrimitives.WriteUInt32LittleEndian(row[17..], endpoint.NativeSize);
			row[21] = stamina;
		}
		return packet;
	}

	public static byte[] BuildHost26(byte slot)
	{
		if (slot > 3)
		{
			throw new InvalidDataException("PARTY_HOST_SLOT");
		}
		return new byte[1] { slot };
	}
}
