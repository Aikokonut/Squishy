using UnityEngine;

/// <summary>
/// Demo stickiness: create breakable HingeJoint2D when a softbody point hits a wall.
/// </summary>
public class SquishyPointSticky : MonoBehaviour
{
	[SerializeField] float breakForce = 35f;
	[SerializeField] LayerMask stickyLayers = ~0;

	HingeJoint2D joint;
	Rigidbody2D rb;

	public void ConfigureForDemo(float newBreakForce)
	{
		breakForce = newBreakForce;
	}

	void Awake()
	{
		rb = GetComponent<Rigidbody2D>();
	}

	void OnCollisionEnter2D(Collision2D other)
	{
		if (joint != null && joint.enabled && joint.connectedBody != null)
			return;

		if (((1 << other.gameObject.layer) & stickyLayers) == 0)
			return;

		Rigidbody2D otherRb = other.rigidbody;
		ContactPoint2D contact = other.GetContact(0);

		if (joint == null)
			joint = gameObject.AddComponent<HingeJoint2D>();

		joint.autoConfigureConnectedAnchor = false;
		joint.anchor = transform.InverseTransformPoint(contact.point);
		if (otherRb != null)
		{
			joint.connectedBody = otherRb;
			joint.connectedAnchor = otherRb.transform.InverseTransformPoint(contact.point);
		}
		else
		{
			joint.connectedBody = null;
			joint.connectedAnchor = contact.point;
		}

		joint.breakForce = breakForce;
		joint.enableCollision = true;
		joint.enabled = true;
	}

	void OnJointBreak2D(Joint2D broken)
	{
		if (broken == joint)
			joint = null;
	}
}
