using UnityEngine;

public class WorldPresenter : Singleton<WorldPresenter>
{
    public EnemyPositionVfxController BloodVFX;

    public void ClearBloodVFX(){
        BloodVFX.ClearParticles();
    }
}
