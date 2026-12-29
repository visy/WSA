namespace AmigaSubsystem;

public static class TitleTests
{
    public static void Run()
    {
        static void Check(string path, string expected)
        {
            string actual = Titles.FromPath(path);
            if (actual != expected)
                throw new Exception($"Expected window title '{expected}' for '{path}', got '{actual}'.");
        }

        Check(@"D:\Drawers\Deluxe Paint III 1989 (Program).scp", "Deluxe Paint III");
        Check("Deluxe_Paint_III__1989_(Art_Disk).SCP", "Deluxe Paint III");
        Check("Turrican II (1991)(Rainbow Arts)(Disk 1 of 2)[cr Foo][t +3].adf", "Turrican II");
        Check("Game 1990 - Disk 2 of 4 [a][AABB22CC].adf.gz", "Game");
        Check("Game_Disc2_1234.hdf", "Game");
        Check("Game - Side B.RDB", "Game");
        Check("Game_1of3_0A1B2C3D.ADF", "Game");
        Check("Game - CRC32 12ABCDEF.adf", "Game");
        Check("Alien_Breed.SLAVE.info", "Alien Breed");
        Check("PT2.3D", "PT2.3D");
        Check("PT2.3D.exe.info", "PT2.3D");
        Check("HippoPlayer_v2.61", "HippoPlayer v2.61");
        Check("1943 - The Battle of Midway.adf", "1943 - The Battle of Midway");
        Check("1000cc Turbo.adf", "1000cc Turbo");
        Check("A320 Airbus.adf", "A320 Airbus");
        Check("Llamatron - 2112.adf", "Llamatron - 2112");
        Check("James Pond 2 - Codename RoboCod (AGA).adf", "James Pond 2 - Codename RoboCod");
        Check("A10TankKiller_v2.0_3Disk.lha", "A10TankKiller");
        Check("BubbleAndSqueak_v2.1-B_AGA_0210.lha", "BubbleAndSqueak");
        Check("1869_v1.0_AGA.lha", "1869");
        Check("4x4OffRoadRacing_v1.0_NTSC_1480.lha", "4x4OffRoadRacing");
        Check("1943.slave", "1943");
        Check("[untitled].adf", "[untitled]");
        Check(".info", "Amiga");
    }
}
