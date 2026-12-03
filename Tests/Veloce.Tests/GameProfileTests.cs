using System;
using System.IO;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Xunit;

namespace Veloce.Tests
{
    public class GameProfileTests
    {
        [Fact]
        public void Repository_SeedsDefaultGamesAndMatchesProcessName()
        {
            var repo = new GameProfileRepository();
            var profiles = repo.GetAllProfiles();
            Assert.NotEmpty(profiles);

            var valProfile = repo.FindByProcessName("VALORANT-Win64-Shipping");
            Assert.NotNull(valProfile);
            Assert.Equal("VALORANT", valProfile.Name);
            Assert.False(valProfile.AutoBoost);
            Assert.Equal(ProcessPriorityLevel.Unchanged, valProfile.Priority);
            Assert.Equal(GameProfile.KeepCurrentPowerPlan, valProfile.PowerPlanGuid);
        }

        [Fact]
        public void Repository_CanAddCustomGameProfile()
        {
            var repo = new GameProfileRepository();
            var custom = new GameProfile
            {
                Name = "TestGameCustom",
                ProcessName = "TestGameProc",
                ExecutablePath = @"C:\Games\TestGame\TestGameProc.exe",
                AutoBoost = true,
                Priority = ProcessPriorityLevel.AboveNormal,
                ProfileType = PerformanceProfileType.Balanced,
                IsCustom = true
            };

            repo.AddOrUpdateProfile(custom);

            var found = repo.FindByProcessName("TestGameProc.exe");
            Assert.NotNull(found);
            Assert.Equal("TestGameCustom", found.Name);
            Assert.Equal(PerformanceProfileType.Balanced, found.ProfileType);

            // Cleanup
            repo.DeleteProfile(found.Id);
        }
    }
}
