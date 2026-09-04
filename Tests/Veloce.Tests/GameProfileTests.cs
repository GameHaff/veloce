using System;
using System.IO;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Xunit;

namespace Veloce.Tests
{
    public class GameProfileTests : IsolatedTest
    {
        [Fact]
        public void Repository_SeedsDefaultGamesAndMatchesProcessName()
        {
            var repo = new GameProfileRepository(StorageRoot);
            var profiles = repo.GetAllProfiles();
            Assert.NotEmpty(profiles);

            var valProfile = repo.FindByProcessName("VALORANT-Win64-Shipping");
            Assert.NotNull(valProfile);
            Assert.Equal("VALORANT", valProfile.Name);
            Assert.True(valProfile.AutoBoost);
            Assert.Equal(ProcessPriorityLevel.High, valProfile.Priority);
        }

        [Fact]
        public void Repository_CanAddCustomGameProfile()
        {
            var repo = new GameProfileRepository(StorageRoot);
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
